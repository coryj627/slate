// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using SlateWindows.Canvas;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W6-1 PR A (#745) facts: the canvas document VM over a REAL
/// <see cref="VaultSession"/> and real <c>.canvas</c> bytes — contracts
/// A1 (one document per path, released on the last close), A3 (the five
/// load states), A4 (the degraded announcement once per document open),
/// A8–A14 (the outline projection, selection, activation and focus),
/// A15 (the persisted surface token), A17 (the scheduler conventions
/// and the §K budget in BOTH scheduling modes) and A19 (the close-gate
/// bypass).
/// </summary>
public sealed class CanvasDocumentTests : IDisposable
{
    private readonly FixtureVault _fixture;
    private readonly VaultSession _session;
    private readonly List<RenderedAnnouncement> _announced = [];

    public CanvasDocumentTests()
    {
        _fixture = FixtureVault.Create(3, "canvas-document");
        WriteCanvasFixtures();
        _session = VaultSession.OpenFilesystem(_fixture.Root);
        using var cancel = new CancelToken();
        _session.ScanInitial(cancel);
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    private void WriteCanvasFixtures()
    {
        // One group holding two text cards and a file card that points
        // at a real note with a real heading, plus a link card and an
        // ungrouped card — enough for every activation arm and for a
        // group boundary in both directions.
        File.WriteAllText(
            Path.Combine(_fixture.Root, "board.canvas"),
            """
            {
              "nodes": [
                {"id":"grp","type":"group","x":-40,"y":-40,"width":560,"height":400,"label":"Research"},
                {"id":"question","type":"text","text":"# Core question\nCan it be accessible?","x":0,"y":0,"width":240,"height":140,"color":"1"},
                {"id":"evidence","type":"text","text":"Evidence so far","x":260,"y":0,"width":220,"height":140},
                {"id":"note","type":"file","file":"note0.md","subpath":"#Note 0","x":0,"y":180,"width":240,"height":140},
                {"id":"link","type":"link","url":"https://example.org/spec","x":640,"y":0,"width":240,"height":140},
                {"id":"loose","type":"text","text":"Unfiled thought","x":0,"y":460,"width":200,"height":100}
              ],
              "edges": [
                {"id":"e1","fromNode":"question","fromSide":"right","toNode":"evidence","toSide":"left","label":"supports"}
              ]
            }
            """);
        // Entries core preserves but cannot show — the t0 §5 banner's
        // subject. Nothing here is a ParseFailed, so the load is READY.
        File.WriteAllText(
            Path.Combine(_fixture.Root, "skipped.canvas"),
            """
            {
              "nodes": [
                {"id":"kept","type":"text","text":"kept","x":0,"y":0,"width":100,"height":50},
                {"id":"no-x","type":"text","text":"no x","y":0,"width":100,"height":50},
                42,
                {"id":"kept","type":"text","text":"duplicate id","x":300,"y":0,"width":100,"height":50}
              ],
              "edges": []
            }
            """);
        // Not JSON at all: CanvasOpenInfo.degraded, which is the
        // PARSE-ERROR state and carries no skipped entries (CD-28).
        File.WriteAllText(
            Path.Combine(_fixture.Root, "broken.canvas"), "{ this is not json");
        File.WriteAllText(Path.Combine(_fixture.Root, "blank.canvas"), "{}");
        // §H TH-11 (E14, IH-47): three file cards whose subpaths are a
        // heading anchor, a block anchor and a heading that does not
        // exist, over a real note with a real block id — the landing
        // facts drive the WORKSPACE's own seam, not a fake.
        File.WriteAllText(
            Path.Combine(_fixture.Root, "blocknote.md"),
            "# Block note\n\nFirst paragraph.\n\nThe referenced paragraph. ^ref1\n\nAfter it.\n");
        File.WriteAllText(
            Path.Combine(_fixture.Root, "anchors.canvas"),
            """
            {
              "nodes": [
                {"id":"head","type":"file","file":"note0.md","subpath":"#Note 0","x":0,"y":0,"width":240,"height":140},
                {"id":"blk","type":"file","file":"blocknote.md","subpath":"#^ref1","x":260,"y":0,"width":240,"height":140},
                {"id":"miss","type":"file","file":"note0.md","subpath":"#Nowhere","x":520,"y":0,"width":240,"height":140}
              ],
              "edges": []
            }
            """);
    }

    private CanvasDocumentViewModel NewDocument(
        string path, bool synchronousForTests = true) =>
        new(
            _session,
            path,
            new CanvasAnnouncer(_announced.Add, TimeSpan.FromMinutes(1)),
            synchronousForTests);

    /// <summary>§G2 TG2-6 (G2-11, G2D-3): Convert Card to Note… writes the note
    /// through the seam FIRST, then retargets the card in one canvas
    /// action; the barrier and refresh land once; the sentence names the
    /// path; undo restores the TEXT card and the note stays.</summary>
    [Fact]
    public void ConvertWritesTheNoteThenRetargetsAndUndoKeepsTheNote()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        var creator = new RecordingNoteCreator(_session);
        workspace.CanvasNoteCreator = creator;
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");
        _announced.Clear();

        workspace.CanvasConvertToNoteCommand.Execute(null);

        var sheet = Assert.IsType<CanvasConvertToNotePrompt>(workspace.CanvasPromptSheet);
        Assert.Equal("Core question.md", sheet.Draft);
        sheet.Draft = "  Converted question.md  ";
        workspace.SubmitCanvasPrompt();
        PumpDispatcher();

        Assert.Null(workspace.CanvasPromptSheet);
        string note = Path.Combine(_fixture.Root, "Converted question.md");
        Assert.True(File.Exists(note));
        Assert.Contains("Can it be accessible?", File.ReadAllText(note));
        Assert.Equal("file", document.RowFor("question")!.Kind);
        Assert.Single(creator.Landed);
        Assert.Equal("Converted question.md", creator.Landed[0]);
        Assert.Contains(_announced, a => a.Text.Contains("Converted to note Converted question.md", StringComparison.Ordinal));

        document.CanvasUndo();

        Assert.Equal("text", document.RowFor("question")!.Kind);
        Assert.True(File.Exists(note));
    }

    /// <summary>§G2 TG2-6 (G2-3, IG2-41/42/43/56): the openers and the
    /// submit's refusals — a file card refuses OnlyTextCardsConvert; a
    /// draft without .md refuses with the sheet kept; a path that exists
    /// refuses NotePathExists with nothing written and no barrier; the
    /// shutdown arm refuses NoteCreateFailed; a slashed, padded, empty
    /// title suggests mac's path.</summary>
    [Fact]
    public void ConvertRefusesTheTypedArmsAndSuggestsMacsPath()
    {
        Assert.Equal("a - b.md", CanvasDocumentViewModel.SuggestedNotePath("  a / b  "));
        Assert.Equal("Untitled.md", CanvasDocumentViewModel.SuggestedNotePath("   "));

        using WorkspaceViewModel workspace = NewWorkspace();
        var creator = new RecordingNoteCreator(_session);
        workspace.CanvasNoteCreator = creator;
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);

        document.SeatSelectionSilently("note");
        _announced.Clear();
        workspace.CanvasConvertToNoteCommand.Execute(null);
        Assert.Null(workspace.CanvasPromptSheet);
        Assert.Contains(_announced, a => a.Text.Contains("text card", StringComparison.OrdinalIgnoreCase));

        document.SeatSelectionSilently("question");
        workspace.CanvasConvertToNoteCommand.Execute(null);
        CanvasPromptViewModel sheet = Assert.IsType<CanvasConvertToNotePrompt>(workspace.CanvasPromptSheet);
        sheet.Draft = "no extension";
        _announced.Clear();
        workspace.SubmitCanvasPrompt();
        Assert.Same(sheet, workspace.CanvasPromptSheet);
        Assert.Contains(_announced, a => a.Text.Contains(".md", StringComparison.Ordinal));

        sheet.Draft = "note0.md";
        _announced.Clear();
        workspace.SubmitCanvasPrompt();
        PumpDispatcher();
        Assert.Same(sheet, workspace.CanvasPromptSheet);
        Assert.Contains(_announced, a => a.Text.Contains("note0.md", StringComparison.Ordinal)
            && a.Text.Contains("already exists", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(creator.Landed);
        Assert.Equal("text", document.RowFor("question")!.Kind);

        creator.Unavailable = true;
        sheet.Draft = "fresh.md";
        _announced.Clear();
        workspace.SubmitCanvasPrompt();
        PumpDispatcher();
        Assert.Same(sheet, workspace.CanvasPromptSheet);
        Assert.Contains(_announced, a => a.Text.Contains("fresh.md", StringComparison.Ordinal)
            && a.Text.Contains("closing", StringComparison.OrdinalIgnoreCase));
        Assert.False(File.Exists(Path.Combine(_fixture.Root, "fresh.md")));
    }

    /// <summary>§G2 TG2-6 (IG2-57, IG2-58): the note LANDED but the canvas
    /// did not retarget (the file moved under the operation) — the funnel
    /// speaks its refusal, the landed-note truth is spoken once after it,
    /// the barrier still lands, and the sheet is a RECOVERY state: Enter
    /// re-speaks and writes nothing, Escape closes.</summary>
    [Fact]
    public void ConvertAfterALandedNoteIsARecoveryStateNotARetry()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        var creator = new RecordingNoteCreator(_session);
        workspace.CanvasNoteCreator = creator;
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");
        workspace.CanvasConvertToNoteCommand.Execute(null);
        var sheet = Assert.IsType<CanvasConvertToNotePrompt>(workspace.CanvasPromptSheet);
        sheet.Draft = "landed.md";
        string canvasPath = Path.Combine(_fixture.Root, "board.canvas");
        File.WriteAllText(canvasPath, File.ReadAllText(canvasPath) + "\n");
        _announced.Clear();

        workspace.SubmitCanvasPrompt();
        PumpDispatcher();

        Assert.Same(sheet, workspace.CanvasPromptSheet);
        Assert.True(sheet.IsRecovery);
        Assert.True(File.Exists(Path.Combine(_fixture.Root, "landed.md")));
        Assert.Single(creator.Landed);
        Assert.Equal("text", document.RowFor("question")!.Kind);
        Assert.Contains(_announced, a => a.Text.Contains("landed.md", StringComparison.Ordinal)
            && a.Text.Contains("still points", StringComparison.OrdinalIgnoreCase));

        _announced.Clear();
        workspace.SubmitCanvasPrompt();
        Assert.Same(sheet, workspace.CanvasPromptSheet);
        Assert.Single(creator.Landed);
        Assert.Contains(_announced, a => a.Text.Contains("still points", StringComparison.OrdinalIgnoreCase));
        workspace.CloseCanvasPrompt();
        Assert.Null(workspace.CanvasPromptSheet);
    }

    /// <summary>The seam over the fixture's real session — the sidebar's
    /// create path in miniature — with the shutdown arm switchable and
    /// every landing recorded.</summary>
    private sealed class RecordingNoteCreator(VaultSession session) : ICanvasNoteCreator
    {
        public bool Unavailable { get; set; }

        public List<string> Landed { get; } = [];

        public CanvasNoteCreateResult TryCreateNote(string path, string content)
        {
            if (Unavailable)
            {
                return new CanvasNoteCreateResult.Unavailable();
            }
            try
            {
                return new CanvasNoteCreateResult.Landed(
                    CreateOutcomes.CreateReporting(session, path, content, Path.GetFileName(path)));
            }
            catch (VaultException.DestinationExists)
            {
                return new CanvasNoteCreateResult.Exists();
            }
            catch (VaultException exception)
            {
                return new CanvasNoteCreateResult.Failed(exception.Message);
            }
        }

        public long TakeCreateIntent() => 0;

        public void NoteLanded(string path, string? caveat, long intentAtGesture) => Landed.Add(path);
    }

    /// <summary>§G2 TG2-4 (E4, G2-9, IG2-23/53): New Card and Create Connected
    /// Card LAND IN THE EDITOR through TE-4's receipt — for an owner that is
    /// still current; an operation whose owner is a tab that is not the
    /// active one opens nothing.</summary>
    [Fact]
    public void NewCardAndCreateConnectedCardLandInTheEditorForACurrentOwner()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");

        workspace.CanvasNewCardCommand.Execute(null);
        PumpDispatcher();
        Assert.NotNull(workspace.CanvasCardEditorSheet);
        workspace.CloseCanvasCardEditor();

        document.SeatSelectionSilently("question");
        workspace.CanvasCreateConnectedCardCommand.Execute(null);
        PumpDispatcher();
        Assert.NotNull(workspace.CanvasCardEditorSheet);
        Assert.Equal(document.Selection.Selected, workspace.CanvasCardEditorSheet!.NodeId);
        workspace.CloseCanvasCardEditor();

        // An owner that moved on: the receipt fires, the workspace opens nothing.
        document.SeatSelectionSilently("question");
        Assert.NotNull(document.CanvasCreateConnectedCard(owner: new object()));
        PumpDispatcher();
        Assert.Null(workspace.CanvasCardEditorSheet);
    }

    /// <summary>§G2 TG2-4 (G2-5): Create Connected Card (Choose Direction)… —
    /// four choices named by placement; Left lands the card left of the
    /// origin and the sheet closes on the landing.</summary>
    [Fact]
    public void TheDirectionPromptCreatesOnTheChosenSide()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("link");
        CanvasSceneNode origin = document.AppliedPublication!.Loaded!.Population.SceneByNode["link"];

        workspace.CanvasCreateConnectedCardDirectionalCommand.Execute(null);

        var sheet = Assert.IsType<CanvasConnectedDirectionPrompt>(workspace.CanvasPromptSheet);
        Assert.Equal(["Below", "Right", "Above", "Left"], sheet.Choices.Select(c => c.Name).ToArray());
        // Right of the link card is free space; the engine honours the hint
        // where there is room (Left is occupied in this fixture).
        sheet.SelectedChoice = sheet.Choices[1];
        workspace.SubmitCanvasPrompt();
        PumpDispatcher();

        Assert.Null(workspace.CanvasPromptSheet);
        string created = document.Selection.Selected!;
        Assert.NotEqual("link", created);
        Assert.True(document.AppliedPublication!.Loaded!.Population.SceneByNode[created].X > origin.X);
    }

    /// <summary>§G2 TG2-3 (G2-6): Add Note to Canvas… — the vault picker in
    /// the card picker's slot lists the vault's notes with the path as
    /// each row's status, the filter narrows, and Enter lands a file
    /// card next to the selection; Add Media… on a vault with no media
    /// refuses NoMediaInVault and presents nothing.</summary>
    [Fact]
    public void AddNoteListsTheVaultsNotesAndAddMediaRefusesAnEmptySet()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");
        int filesBefore = document.AppliedPublication!.Loaded!.Population.SceneNodes.Count(n => n.Kind == "file");

        workspace.CanvasAddNoteCommand.Execute(null);

        var sheet = Assert.IsType<CanvasVaultFilePickerViewModel>(workspace.CanvasCardPickerSheet);
        Assert.Equal("Note picker", sheet.SheetName);
        Assert.True(sheet.Rows.Length >= 3);
        Assert.All(sheet.Rows, row => Assert.EndsWith(".md", row.Value));
        Assert.All(sheet.Rows, row => Assert.Equal(row.Value, row.Status));
        sheet.Filter = "note1";
        Assert.Single(sheet.Rows);
        Assert.Equal("note1.md", sheet.SelectedRow?.Value);

        workspace.ConfirmCanvasCardPick();

        Assert.Null(workspace.CanvasCardPickerSheet);
        Assert.Equal(
            filesBefore + 1,
            document.AppliedPublication!.Loaded!.Population.SceneNodes.Count(n => n.Kind == "file"));

        _announced.Clear();
        workspace.CanvasAddMediaCommand.Execute(null);
        Assert.Null(workspace.CanvasCardPickerSheet);
        Assert.Contains(_announced, a => a.Text.Contains("media", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>§G2 TG2-3 (G2-6, G2D-8): Locate File… refuses a card that is
    /// not a file card, presents the union of notes and media for a file
    /// card, and a pick repoints it.</summary>
    [Fact]
    public void LocateFileRefusesANonFileCardAndRepointsAFileCard()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);

        document.SeatSelectionSilently("question");
        _announced.Clear();
        workspace.CanvasLocateFileCommand.Execute(null);
        Assert.Null(workspace.CanvasCardPickerSheet);
        Assert.Contains(_announced, a => a.Text.Contains("file card", StringComparison.OrdinalIgnoreCase));

        document.SeatSelectionSilently("note");
        workspace.CanvasLocateFileCommand.Execute(null);
        var sheet = Assert.IsType<CanvasVaultFilePickerViewModel>(workspace.CanvasCardPickerSheet);
        Assert.Equal("File picker", sheet.SheetName);
        sheet.Filter = "note2";
        Assert.Equal("note2.md", sheet.SelectedRow?.Value);

        workspace.ConfirmCanvasCardPick();

        Assert.Null(workspace.CanvasCardPickerSheet);
        Assert.Contains("\"file\":\"note2.md\"", File.ReadAllText(Path.Combine(_fixture.Root, "board.canvas")));
    }

    /// <summary>§G2 TG2-3 (IG2-19/49/50): the request's three checks — a
    /// superseded generation (a second open replaces the first; the
    /// first sheet's pick is a guess), a moved loaded identity, and an
    /// owner that is no longer the active tab — each refuse
    /// PickDifferentTarget with nothing written.</summary>
    [Fact]
    public void AStaleVaultPickRefusesPickDifferentTarget()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");
        string before = File.ReadAllText(Path.Combine(_fixture.Root, "board.canvas"));

        workspace.CanvasAddNoteCommand.Execute(null);
        var first = Assert.IsType<CanvasVaultFilePickerViewModel>(workspace.CanvasCardPickerSheet);
        workspace.CanvasAddNoteCommand.Execute(null);
        var second = Assert.IsType<CanvasVaultFilePickerViewModel>(workspace.CanvasCardPickerSheet);
        Assert.NotSame(first, second);
        _announced.Clear();
        Assert.False(first.Confirm());
        Assert.Contains(_announced, a => a.Text.Contains("different", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(before, File.ReadAllText(Path.Combine(_fixture.Root, "board.canvas")));

        document.Load();
        _announced.Clear();
        Assert.False(second.Confirm());
        Assert.Contains(_announced, a => a.Text.Contains("different", StringComparison.OrdinalIgnoreCase));
        workspace.CloseCanvasCardPicker();

        document.SeatSelectionSilently("question");
        workspace.CanvasAddNoteCommand.Execute(null);
        Assert.IsType<CanvasVaultFilePickerViewModel>(workspace.CanvasCardPickerSheet);
        workspace.OpenPath("note0.md", WorkspaceOpenTarget.NewTab);
        Assert.NotSame(tab, workspace.ActiveGroup.ActiveTab);
        _announced.Clear();
        workspace.ConfirmCanvasCardPick();
        Assert.NotNull(workspace.CanvasCardPickerSheet);
        Assert.Contains(_announced, a => a.Text.Contains("different", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(before, File.ReadAllText(Path.Combine(_fixture.Root, "board.canvas")));
    }

    /// <summary>§G2 TG2-2 (G2-5, IG2-15, IG2-19/35): Move into Group… lists
    /// EVERY group in reading order and moves the card; a submit against a
    /// reloaded document refuses PickDifferentTarget with the sheet kept.</summary>
    [Fact]
    public void MoveIntoGroupPromptListsEveryGroupAndRefusesAStaleSubmit()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        // A fresh EMPTY group to move into — the fixture's own group is
        // too crowded for the engine to place a card inside it, which is
        // the verb's NoFreeSpaceInGroup refusal, not this fact's subject.
        Assert.NotNull(document.CanvasNewGroup("Zone"));
        document.SeatSelectionSilently("loose");

        workspace.CanvasMoveIntoGroupCommand.Execute(null);

        var sheet = Assert.IsType<CanvasMoveIntoGroupPrompt>(workspace.CanvasPromptSheet);
        Assert.Equal(2, sheet.Choices.Length);
        Assert.Equal("grp", sheet.Choices.Single(c => c.Name.Contains("Research", StringComparison.Ordinal)).Value);
        Assert.Contains(sheet.Choices, c => c.Name.Contains("Zone", StringComparison.Ordinal));
        Assert.Same(tab, sheet.Context.Owner);

        // A reload between open and submit: the identity moved.
        document.Load();
        _announced.Clear();
        workspace.SubmitCanvasPrompt();
        Assert.Same(sheet, workspace.CanvasPromptSheet);
        Assert.Contains(_announced, a => a.Text.Contains("different", StringComparison.OrdinalIgnoreCase));
        workspace.CloseCanvasPrompt();

        document.SeatSelectionSilently("loose");
        workspace.CanvasMoveIntoGroupCommand.Execute(null);
        CanvasPromptViewModel again = workspace.CanvasPromptSheet!;
        again.SelectedChoice = again.Choices.Single(c => c.Name.Contains("Zone", StringComparison.Ordinal));
        workspace.SubmitCanvasPrompt();
        PumpDispatcher();

        Assert.Null(workspace.CanvasPromptSheet);
        Assert.Contains("Zone", document.Outline.First(r => r.NodeId == "loose").GroupPath);
    }

    /// <summary>§G2 TG2-7 (IG2-60, TG-0's rule): a node row's selection
    /// verb seats ITS row silently before the verb — the mark lands on
    /// the row the menu was opened on, wherever the selection stood.
    /// </summary>
    [Fact]
    public void ANodeRowsSelectionVerbSeatsItsRowBeforeTheVerb()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);

        document.SeatSelectionSilently("link");
        CanvasContextDispatch.Execute(
            document,
            new CanvasContextTarget.Node("evidence", "text", false),
            CanvasContextVerb.ToggleMark,
            tab,
            () => { });
        Assert.True(document.Selection.IsMarked("evidence"));
        Assert.False(document.Selection.IsMarked("link"));
        Assert.Equal("evidence", document.Selection.Selected);
    }

    /// <summary>§G2 TG2-7 (G2-12, IG2-60): a connection row's verbs act
    /// on the CAPTURED edge from its seated source — Edit opens the
    /// direction stage for that edge with no picker, Delete removes
    /// that edge — and the selection lands on the SOURCE, never the
    /// other endpoint, wherever it stood before the dispatch.</summary>
    [Fact]
    public void AConnectionRowsVerbsActOnTheCapturedEdgeFromItsSeatedSource()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);

        document.SeatSelectionSilently("evidence");
        CanvasNeighbor captured = Assert.Single(document.NeighborsOf("evidence"));
        var target = new CanvasContextTarget.Connection("evidence", captured);

        // The selection moved on after the rows were captured: the
        // dispatch seats the SOURCE, not the other endpoint.
        document.SeatSelectionSilently("link");
        CanvasContextDispatch.Execute(document, target, CanvasContextVerb.EditConnection, tab, () => { });
        Assert.IsType<CanvasEditConnectionDirectionPrompt>(workspace.CanvasPromptSheet);
        Assert.Equal("evidence", document.Selection.Selected);
        workspace.CloseCanvasPrompt();

        document.SeatSelectionSilently("link");
        CanvasContextDispatch.Execute(document, target, CanvasContextVerb.DeleteConnection, tab, () => { });
        Assert.DoesNotContain(
            document.AppliedPublication!.Loaded!.Population.SceneEdges, e => e.EdgeId == "e1");
        Assert.Equal("evidence", document.Selection.Selected);
        Assert.Empty(document.NeighborsOf("evidence"));
    }

    /// <summary>§G2 TG2-2 (G2-5, IG2-46, IG2-13): the connection verbs follow
    /// mac's cardinality — none refuses NoConnections and presents
    /// nothing, ONE routes directly, and the delete sentence names the
    /// OTHER endpoint as the selected card sees it.</summary>
    [Fact]
    public void DeleteConnectionFollowsMacsCardinalityAndNamesTheOtherEndpoint()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);

        document.SeatSelectionSilently("link");
        _announced.Clear();
        workspace.CanvasDeleteConnectionCommand.Execute(null);
        Assert.Null(workspace.CanvasPromptSheet);
        Assert.Contains(_announced, a => a.Text.Contains("no connections", StringComparison.OrdinalIgnoreCase));

        // "evidence" is e1's TO node; the selected-relative sentence names
        // the other endpoint, "Core question", never the to-node itself.
        document.SeatSelectionSilently("evidence");
        _announced.Clear();
        workspace.CanvasDeleteConnectionCommand.Execute(null);
        Assert.Null(workspace.CanvasPromptSheet);
        Assert.DoesNotContain(
            document.AppliedPublication!.Loaded!.Population.SceneEdges, e => e.EdgeId == "e1");
        Assert.Contains(
            _announced,
            a => a.Text.Contains("Deleted connection", StringComparison.Ordinal)
                && a.Text.Contains("Core question", StringComparison.Ordinal)
                && !a.Text.Contains("Evidence so far", StringComparison.Ordinal));
    }

    /// <summary>§G2 TG2-2 (G2-4, G2-5, G2D-2, IG2-9/12/14/44/47): with MANY
    /// connections the picker presents rows named by the outline's render
    /// with the ordinal status; Edit Connection then ADVANCES — the
    /// picker to the direction stage (a different sheet, preselected
    /// from the edge), the direction to the label stage (prefilled) —
    /// and the one write lands the chosen direction and a null label;
    /// Escape at a stage changes nothing.</summary>
    [Fact]
    public void EditConnectionAdvancesThroughItsStagesAndWritesOnce()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.CanvasConnect("question", "loose", "second");
        document.SeatSelectionSilently("question");

        workspace.CanvasEditConnectionCommand.Execute(null);

        var pick = Assert.IsType<CanvasPickConnectionPrompt>(workspace.CanvasPromptSheet);
        Assert.Equal(2, pick.Choices.Length);
        Assert.Equal("connection 1 of 2", pick.Choices[0].Status);
        Assert.Equal("connection 2 of 2", pick.Choices[1].Status);
        Assert.Contains("Evidence so far", pick.Choices.Single(c => c.Value == "e1").Name);
        pick.SelectedChoice = pick.Choices.Single(c => c.Value == "e1");

        // Escape at the picker: nothing changes.
        workspace.CloseCanvasPrompt();
        Assert.Contains("\"label\":\"supports\"", File.ReadAllText(Path.Combine(_fixture.Root, "board.canvas")));

        workspace.CanvasEditConnectionCommand.Execute(null);
        pick = Assert.IsType<CanvasPickConnectionPrompt>(workspace.CanvasPromptSheet);
        pick.SelectedChoice = pick.Choices.Single(c => c.Value == "e1");
        workspace.SubmitCanvasPrompt();

        var direction = Assert.IsType<CanvasEditConnectionDirectionPrompt>(workspace.CanvasPromptSheet);
        Assert.NotSame(pick, direction);
        Assert.Equal(4, direction.Choices.Length);
        Assert.Equal(nameof(CanvasConnectionDirection.ToTarget), direction.SelectedChoice?.Value);
        Assert.Equal("Points at the target", direction.SelectedChoice?.Name);
        direction.SelectedChoice = direction.Choices.Single(c => c.Name == "Both directions");
        workspace.SubmitCanvasPrompt();

        var label = Assert.IsType<CanvasEditConnectionLabelPrompt>(workspace.CanvasPromptSheet);
        Assert.Equal("supports", label.Draft);
        Assert.Equal(CanvasConnectionDirection.Both, label.Direction);
        label.Draft = string.Empty;
        workspace.SubmitCanvasPrompt();
        PumpDispatcher();

        Assert.Null(workspace.CanvasPromptSheet);
        CanvasSceneEdge edge = document.AppliedPublication!.Loaded!.Population.SceneEdges.Single(e => e.EdgeId == "e1");
        Assert.Null(edge.Label);
        Assert.True(edge.FromArrow);
        Assert.True(edge.ToArrow);
    }

    /// <summary>§G2 TG2-1 (G2-2, G2D-11): New Group… from the palette — the
    /// prompt, then mac's label rule: an empty draft is a NULL label the
    /// verb speaks as "Untitled"; a draft with spaces is written
    /// untrimmed. Pending closes when the operation lands.</summary>
    [Fact]
    public void ANewGroupPromptFollowsMacsLabelRule()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");
        _announced.Clear();

        workspace.CanvasNewGroupCommand.Execute(null);
        var sheet = Assert.IsType<CanvasNewGroupPrompt>(workspace.CanvasPromptSheet);
        Assert.True(sheet.HasTextField);
        workspace.SubmitCanvasPrompt();
        PumpDispatcher();

        Assert.Null(workspace.CanvasPromptSheet);
        Assert.Contains(
            _announced,
            a => a.Text.Contains("Created group \"Untitled\"", StringComparison.Ordinal));

        workspace.CanvasNewGroupCommand.Execute(null);
        workspace.CanvasPromptSheet!.Draft = "  Q3 ";
        workspace.SubmitCanvasPrompt();
        PumpDispatcher();

        Assert.Contains(
            document.AppliedPublication!.Loaded!.Population.SceneNodes,
            n => n.Kind == "group" && n.Title == "  Q3 ");
    }

    /// <summary>§G2 TG2-1 (G2-5, G2D-10): Add Link Card… — a non-URL
    /// answers Refused through the verb's NotAUrl arm with the sheet and
    /// draft kept; a URL with surrounding whitespace is TRIMMED and lands
    /// a link card, the sheet closing on the landing.</summary>
    [Fact]
    public void AnAddLinkPromptTrimsAndRefusesANonUrl()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");
        int linksBefore = document.AppliedPublication!.Loaded!.Population.SceneNodes
            .Count(n => n.Kind == "link");

        workspace.CanvasAddLinkCommand.Execute(null);
        CanvasPromptViewModel sheet = Assert.IsType<CanvasAddLinkPrompt>(workspace.CanvasPromptSheet);
        sheet.Draft = "not a url";
        _announced.Clear();
        workspace.SubmitCanvasPrompt();
        PumpDispatcher();

        Assert.Same(sheet, workspace.CanvasPromptSheet);
        Assert.Equal("not a url", sheet.Draft);
        Assert.Contains(_announced, a => a.Text.Contains("URL", StringComparison.OrdinalIgnoreCase));

        sheet.Draft = "  https://example.org/a  ";
        workspace.SubmitCanvasPrompt();
        PumpDispatcher();

        Assert.Null(workspace.CanvasPromptSheet);
        Assert.Equal(
            linksBefore + 1,
            document.AppliedPublication!.Loaded!.Population.SceneNodes.Count(n => n.Kind == "link"));
        // The TRIMMED url is what lands (Uri parsing forgives the spaces;
        // the file must not carry them).
        string bytes = File.ReadAllText(Path.Combine(_fixture.Root, "board.canvas"));
        Assert.Contains("\"url\":\"https://example.org/a\"", bytes);
        Assert.DoesNotContain("  https://example.org/a", bytes);
    }

    /// <summary>§G2 TG2-1 (G2-7, IG2-51): a GROUP's palette Delete asks —
    /// E8's Ungroup-or-Cancel confirmation. Cancel changes nothing and
    /// closes; Ungroup removes the frame and keeps its cards.</summary>
    [Fact]
    public void AGroupsDeleteAsksUngroupOrCancel()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("grp");
        int nodesBefore = document.AppliedPublication!.Loaded!.Population.SceneNodes.Length;

        workspace.CanvasDeleteCommand.Execute(null);

        var sheet = Assert.IsType<CanvasUngroupConfirmPrompt>(workspace.CanvasPromptSheet);
        Assert.Equal(2, sheet.Choices.Length);
        Assert.Equal("ungroup", sheet.SelectedChoice?.Value);
        sheet.SelectedChoice = sheet.Choices[1];
        workspace.SubmitCanvasPrompt();
        Assert.Null(workspace.CanvasPromptSheet);
        Assert.Equal(nodesBefore, document.AppliedPublication!.Loaded!.Population.SceneNodes.Length);

        document.SeatSelectionSilently("grp");
        workspace.CanvasDeleteCommand.Execute(null);
        workspace.SubmitCanvasPrompt();

        Assert.Null(workspace.CanvasPromptSheet);
        Assert.DoesNotContain(
            document.AppliedPublication!.Loaded!.Population.SceneNodes, n => n.NodeId == "grp");
        Assert.Contains(
            document.AppliedPublication!.Loaded!.Population.SceneNodes, n => n.NodeId == "question");
    }

    /// <summary>§G2 TG2-1 (G2-4, IG2-44, IG2-47): the submit answer is a
    /// sealed family — Advanced cannot exist without its successor, the
    /// three plain answers are values — and a choice carries a status the
    /// sheet's rows bind onto the item's UIA ItemStatus.</summary>
    [Fact]
    public void TheSubmitFamilyAndTheChoiceStatusAreShapedAsFrozen()
    {
        Assert.Throws<ArgumentNullException>(() => new CanvasPromptSubmit.Advanced(null!));
        Assert.Equal(CanvasPromptSubmit.Refused, CanvasPromptSubmit.Refused);
        Assert.NotEqual(CanvasPromptSubmit.Refused, CanvasPromptSubmit.Completed);
        Assert.Equal("s", new CanvasPromptChoice("v", "n", "s").Status);
        Assert.Null(new CanvasPromptChoice("v", "n").Status);

        string xaml = File.ReadAllText(Path.Combine(SourceText.ShellSourceRoot(), "MainWindow.xaml"));
        int list = xaml.IndexOf("AutomationProperties.AutomationId=\"CanvasPromptChoices\"", StringComparison.Ordinal);
        Assert.True(list >= 0);
        int end = xaml.IndexOf("</ListBox>", list, StringComparison.Ordinal);
        Assert.Contains(
            "Property=\"AutomationProperties.ItemStatus\" Value=\"{Binding Status}\"",
            xaml[list..end]);
        // §G2 TG2-9: the item's UIA NAME is the choice's Name — a bound
        // record's container otherwise names itself by ToString, which the
        // journey heard as "CanvasPromptChoice { Value = … }". The picker's
        // rows carry their Label the same way. Both read it under the
        // sibling rule (W7-7 PR 3, #1246, R-4), so two choices that share a
        // name still read apart: the host declares the property, and the
        // container's Name reads the rule (ItemContainerNameCensus pins
        // both; ItemContainerNameBindingTests hosts them).
        const string siblingName =
            "Property=\"AutomationProperties.Name\" Value=\"{Binding RelativeSource={RelativeSource Self}, "
            + "Converter={x:Static local:SiblingNames.Converter}}\"";
        Assert.Contains("local:SiblingNames.NamePath=\"Name\"", xaml[list..end]);
        Assert.Contains(siblingName, xaml[list..end]);
        int picker = xaml.IndexOf("AutomationProperties.AutomationId=\"CanvasCardPickerRows\"", StringComparison.Ordinal);
        Assert.True(picker >= 0);
        int pickerEnd = xaml.IndexOf("</ListBox>", picker, StringComparison.Ordinal);
        Assert.Contains("local:SiblingNames.NamePath=\"Label\"", xaml[picker..pickerEnd]);
        Assert.Contains(siblingName, xaml[picker..pickerEnd]);
    }

    /// <summary>§G2 TG2-0 (G2-1): the five front-door commands over §E's
    /// surfaced verbs reach the document from the workspace — Delete
    /// removes the seated card, Edit Card Text opens the editor sheet,
    /// Rename Group and Set Color present their prompts, Clear Color
    /// runs Set Color's null arm with the TAB as the operation's owner.</summary>
    [Fact]
    public void TheFrontDoorCommandsReachTheDocument()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");

        workspace.CanvasSetColorCommand.Execute(null);
        Assert.IsType<CanvasSetColorPrompt>(workspace.CanvasPromptSheet);
        workspace.CloseCanvasPrompt();

        Assert.NotNull(document.CanvasSetColor("2"));
        Assert.Equal("2", document.AppliedPublication!.Loaded!.Population.SceneByNode["question"].Color);
        workspace.CanvasClearColorCommand.Execute(null);
        Assert.Null(document.AppliedPublication!.Loaded!.Population.SceneByNode["question"].Color);

        workspace.CanvasEditCardCommand.Execute(null);
        Assert.NotNull(workspace.CanvasCardEditorSheet);
        workspace.CloseCanvasCardEditor();

        document.SeatSelectionSilently("grp");
        workspace.CanvasRenameGroupCommand.Execute(null);
        Assert.IsType<CanvasRenameGroupPrompt>(workspace.CanvasPromptSheet);
        workspace.CloseCanvasPrompt();

        document.SeatSelectionSilently("question");
        workspace.CanvasDeleteCommand.Execute(null);
        Assert.DoesNotContain(
            document.AppliedPublication!.Loaded!.Population.Outline,
            row => row.NodeId == "question");
    }

    /// <summary>§G PR review round 1: the workspace's mark commands —
    /// the palette's and the chords' targets — REACH the document:
    /// Toggle Mark marks the seated card, Show Marked Cards presents
    /// the list, the sheet's Clear All Marks button command clears and
    /// closes it, Clear Marks clears without a sheet.</summary>
    [Fact]
    public void TheWorkspaceMarkCommandsReachTheDocument()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");

        workspace.CanvasToggleMarkCommand.Execute(null);

        Assert.Contains("question", document.AppliedPublication!.MarkedIntent);

        workspace.CanvasShowMarksCommand.Execute(null);

        var sheet = Assert.IsType<CanvasMarksListPrompt>(workspace.CanvasPromptSheet);
        Assert.True(sheet.HasRows);
        Assert.True(sheet.ShowsClearMarks);

        workspace.CanvasPromptClearMarksCommand.Execute(null);

        Assert.Null(workspace.CanvasPromptSheet);
        Assert.Empty(document.AppliedPublication!.MarkedIntent);

        workspace.CanvasToggleMarkCommand.Execute(null);
        Assert.Single(document.AppliedPublication!.MarkedIntent);

        workspace.CanvasClearMarksCommand.Execute(null);

        Assert.Empty(document.AppliedPublication!.MarkedIntent);
    }

    /// <summary>§G PR review round 1: the workspace's bulk commands
    /// reach the document — Color Marked and Group Marked present their
    /// prompts for the marked set, Delete Marked removes it in one
    /// action and the marks go with it.</summary>
    [Fact]
    public void TheWorkspaceBulkCommandsReachTheDocument()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");
        workspace.CanvasToggleMarkCommand.Execute(null);

        workspace.CanvasColorMarkedCommand.Execute(null);

        Assert.IsType<CanvasSetColorPrompt>(workspace.CanvasPromptSheet);
        workspace.CloseCanvasPrompt();

        workspace.CanvasGroupMarkedCommand.Execute(null);

        Assert.IsType<CanvasGroupMarkedPrompt>(workspace.CanvasPromptSheet);
        workspace.CloseCanvasPrompt();

        workspace.CanvasDeleteMarkedCommand.Execute(null);

        Assert.DoesNotContain(
            document.AppliedPublication!.Loaded!.Population.Outline,
            row => row.NodeId == "question");
        Assert.Empty(document.AppliedPublication!.MarkedIntent);
    }

    /// <summary>§G TG-6 (IG-53, the reachable row): a RELOAD while the
    /// marks list is open — the one displacement the shipped machinery
    /// can produce — carries the marks and the list reprojects; the
    /// sheet stands.</summary>
    [Fact]
    public void AReloadKeepsTheMarksAndTheListReprojects()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");
        document.ToggleMark();
        document.OpenMarksList(tab);
        var sheet = Assert.IsType<CanvasMarksListPrompt>(workspace.CanvasPromptSheet);

        document.Load();

        Assert.Contains("question", document.AppliedPublication!.MarkedIntent);
        Assert.Same(sheet, workspace.CanvasPromptSheet);
        Assert.Equal(["question"], sheet.Choices.Select(c => c.Value!).ToArray());
    }

    /// <summary>§G TG-2 (G4, IG-10): opening reads STORE emptiness —
    /// an empty store refuses NoMarks and presents nothing.</summary>
    [Fact]
    public void OpeningWithAnEmptyStoreRefusesNoMarks()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);

        document.OpenMarksList(tab);

        Assert.Null(workspace.CanvasPromptSheet);
        Assert.Contains(
            _announced,
            a => a.Text.Contains("No marks", StringComparison.Ordinal));
    }

    /// <summary>§G TG-2 (IG-36/IG-44/IG-54): rows are the LIVE
    /// projection in reading order, named as every projection names a
    /// card; an external unmark reprojects with the successor active;
    /// the store emptying closes the sheet.</summary>
    [Fact]
    public void TheListProjectsRowsLiveAndClosesWhenTheStoreEmpties()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("evidence");
        document.ToggleMark();
        document.SeatSelectionSilently("question");
        document.ToggleMark();

        document.OpenMarksList(tab);
        var sheet = Assert.IsType<CanvasMarksListPrompt>(workspace.CanvasPromptSheet);
        Assert.Equal(["question", "evidence"], sheet.Choices.Select(c => c.Value!).ToArray());
        Assert.All(sheet.Choices, c => Assert.EndsWith(", marked", c.Name, StringComparison.Ordinal));
        Assert.Equal("Marked Cards (2)", sheet.Title);
        Assert.Same(tab, sheet.Owner);

        _ = document.Unmark("question");
        Assert.Same(sheet, workspace.CanvasPromptSheet);
        Assert.Equal(["evidence"], sheet.Choices.Select(c => c.Value!).ToArray());
        Assert.Equal("evidence", sheet.SelectedChoice?.Value);
        Assert.Equal("Marked Cards (1)", sheet.Title);

        _ = document.Unmark("evidence");
        Assert.Null(workspace.CanvasPromptSheet);
    }

    /// <summary>§G TG-2 (IG-39): Enter JUMPS — the sheet closes FIRST,
    /// the A14 landing is raised after, addressed to the captured owner;
    /// the seat is silent (no moved-to line). W7-7 PR 8 (codex PR 8
    /// round 9): "after" is the same turn — the landing is raised the
    /// moment the workspace cleared the sheet, never posted behind input
    /// the reader queued.</summary>
    [Fact]
    public void JumpClosesFirstThenLandsThroughA14()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("evidence");
        document.ToggleMark();
        document.SeatSelectionSilently("question");
        document.OpenMarksList(tab);
        Assert.IsType<CanvasMarksListPrompt>(workspace.CanvasPromptSheet);
        _announced.Clear();
        bool closedWhenAsked = false;
        workspace.CanvasNodeLandingRequested += (_, _) => closedWhenAsked = workspace.CanvasPromptSheet is null;

        workspace.SubmitCanvasPrompt();

        // Closed first, then landed — in the one turn, nothing pumped.
        Assert.Null(workspace.CanvasPromptSheet);
        Assert.True(closedWhenAsked, "the jump's landing was asked for before the sheet closed");
        Assert.Same(tab, document.FocusRequest?.Owner);
        Assert.Equal("evidence", document.FocusRequest?.NodeId);
        Assert.Equal("evidence", document.Selection.Selected);
        Assert.DoesNotContain(
            _announced,
            a => a.Text.Contains("Evidence so far", StringComparison.Ordinal));
    }

    /// <summary>§G TG-2 (IG-8/IG-9): Delete unmarks the active row —
    /// spoken — the sheet stays, the successor takes the highlight.</summary>
    [Fact]
    public void DeleteUnmarksTheActiveRowKeepingTheSheet()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");
        document.ToggleMark();
        document.SeatSelectionSilently("evidence");
        document.ToggleMark();
        document.OpenMarksList(tab);
        var sheet = Assert.IsType<CanvasMarksListPrompt>(workspace.CanvasPromptSheet);
        Assert.Equal("question", sheet.SelectedChoice?.Value);
        _announced.Clear();

        workspace.DeleteOnCanvasPrompt();

        Assert.Same(sheet, workspace.CanvasPromptSheet);
        Assert.Equal(["evidence"], sheet.Choices.Select(c => c.Value!).ToArray());
        Assert.Equal("evidence", sheet.SelectedChoice?.Value);
        Assert.Contains(
            _announced,
            a => a.Text.Contains("Unmarked", StringComparison.Ordinal));
    }

    /// <summary>§G TG-2 (IG-43): a ghost-only store opens a ZERO-ROW
    /// list — the rows cannot take focus, the Clear control shows and
    /// closes the sheet having emptied the store.</summary>
    [Fact]
    public void AGhostOnlyStoreOpensAZeroRowListAndClearCloses()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("loose");
        document.ToggleMark();
        document.CanvasDeleteSelection();
        Assert.Contains("loose", document.AppliedPublication!.MarkedIntent);

        document.OpenMarksList(tab);
        var sheet = Assert.IsType<CanvasMarksListPrompt>(workspace.CanvasPromptSheet);
        Assert.False(sheet.HasRows);
        Assert.True(sheet.ShowsClearMarks);
        Assert.Equal("Marked Cards (0)", sheet.Title);
        _announced.Clear();

        workspace.ClearMarksFromCanvasPrompt();

        Assert.Null(workspace.CanvasPromptSheet);
        Assert.Contains(
            _announced,
            a => a.Text.Contains("Cleared 1 mark", StringComparison.Ordinal));
    }

    /// <summary>§G TG-2 (IG-42/GD-6): a Jump onto a filtered-out row
    /// clears the filter with its line fired NOW, then lands.</summary>
    [Fact]
    public void AFilteredRowJumpClearsTheFilterFirst()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("evidence");
        document.ToggleMark();
        document.FilterText = "question";
        Assert.True(document.FilterActive);
        Assert.DoesNotContain(document.FilteredOutline, r => r.NodeId == "evidence");

        document.OpenMarksList(tab);
        var sheet = Assert.IsType<CanvasMarksListPrompt>(workspace.CanvasPromptSheet);
        Assert.Equal("evidence", sheet.SelectedChoice?.Value);
        _announced.Clear();

        workspace.SubmitCanvasPrompt();

        Assert.False(document.FilterActive);
        Assert.Contains(
            _announced,
            a => a.Text.Contains("ilter", StringComparison.Ordinal));
        PumpDispatcher();
        Assert.Equal("evidence", document.FocusRequest?.NodeId);
    }

    /// <summary>§G TG-1 (IG-38): a submit's sheet closes when its
    /// OPERATION LANDS — not on the keypress: Pending keeps the sheet
    /// until the posted landing runs, then the exact sheet closes and
    /// the write is on disk.</summary>
    [Fact]
    public void ASubmitClosesOnlyWhenItsOperationLands()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);

        document.RequestGroupRename("grp");
        var sheet = Assert.IsType<CanvasRenameGroupPrompt>(workspace.CanvasPromptSheet);
        Assert.Equal("grp", sheet.GroupId);
        Assert.Equal("Research", sheet.Draft);
        sheet.Draft = "Research 2";

        workspace.SubmitCanvasPrompt();
        Assert.Same(sheet, workspace.CanvasPromptSheet);

        PumpDispatcher();
        Assert.Null(workspace.CanvasPromptSheet);
        Assert.Contains(
            "Research 2",
            File.ReadAllText(Path.Combine(_fixture.Root, "board.canvas")));
    }

    /// <summary>§G TG-1 (IG-38): a REFUSED submit keeps the sheet and
    /// its draft — the connect's target vanished, the verb refused,
    /// nothing closes, before or after the pump.</summary>
    [Fact]
    public void ARefusedSubmitKeepsTheSheetAndDraft()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.SeatSelectionSilently("question");
        document.OpenCardPicker(CanvasCardPickerPurpose.ConnectTo);
        Assert.True(document.HandleCardPick(
            document.LastCardPickerRequestForTests!, "evidence"));
        var sheet = Assert.IsType<CanvasConnectLabelPrompt>(workspace.CanvasPromptSheet);
        Assert.Equal("evidence", sheet.Stage.TargetId);

        document.SeatSelectionSilently("evidence");
        document.CanvasDeleteSelection();
        sheet.Draft = "late";
        workspace.SubmitCanvasPrompt();

        Assert.Same(sheet, workspace.CanvasPromptSheet);
        Assert.Equal("late", sheet.Draft);
        PumpDispatcher();
        Assert.Same(sheet, workspace.CanvasPromptSheet);
    }

    /// <summary>§G TG-1 (IG-38): re-entrant opening is REFUSED, never
    /// an overwrite.</summary>
    [Fact]
    public void AReentrantOpenIsRefusedNotOverwritten()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);

        document.RequestGroupRename("grp");
        CanvasPromptViewModel first = workspace.CanvasPromptSheet!;
        document.RequestGroupRename("grp");

        Assert.Same(first, workspace.CanvasPromptSheet);
        Assert.False(workspace.TryPresentCanvasPrompt(
            CanvasPromptViewModel.SetColor(document)));
    }

    /// <summary>§G TG-1 (IG-38): a stale landing closes only ITS sheet
    /// — after Escape and a successor prompt, the earlier operation's
    /// landing leaves the successor standing.</summary>
    [Fact]
    public void AStaleLandingNeverClosesASuccessorSheet()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        document.RequestGroupRename("grp");
        workspace.CanvasPromptSheet!.Draft = "Renamed";
        workspace.SubmitCanvasPrompt();

        workspace.CloseCanvasPrompt();
        document.SeatSelectionSilently("question");
        document.RequestSetColor();
        CanvasPromptViewModel successor = workspace.CanvasPromptSheet!;
        Assert.IsType<CanvasSetColorPrompt>(successor);

        PumpDispatcher();
        Assert.Same(successor, workspace.CanvasPromptSheet);
    }

    // W7-7 PR 8 (OD-12's one entry): the funnel only asks; the shell raises
    // the landing request, and these facts host the canvas surface without the
    // shell (ShellLandingStandIn).
    private WorkspaceViewModel NewWorkspace(Action<A11yEvent>? announce = null) =>
        new WorkspaceViewModel(
            _session,
            _fixture.Root,
            () => [],
            announce ?? (_ => { }),
            startInteractionBackgroundWork: false,
            announceRendered: _announced.Add).WithShellLandings();

    private static CanvasOutlineRow Row(CanvasDocumentViewModel document, string nodeId) =>
        Assert.IsType<CanvasOutlineRow>(document.RowFor(nodeId));

    // --- A1: the registry ------------------------------------------------

    /// <summary>
    /// Closing the pane a request was addressed to cancels it, even
    /// though the document lives on in another pane.
    /// </summary>
    /// <remarks>
    /// Retirement does not cover this: the document is not being
    /// retired. No peer may take the request (the address gate is doing
    /// its job), nothing supersedes it, and the closed tab's object
    /// graph stays reachable through it — a stranded request with no
    /// expiry, which is half of what made the un-addressed version
    /// wrong. Taken where the TAB SET changes, not in `Unloaded`, which
    /// also fires when a pane is merely hidden and whose request must
    /// survive.
    /// </remarks>
    [Fact]
    public void ClosingTheAddressedPaneCancelsItsPendingRequests() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel first =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(first.Canvas);

        // A second pane on the SAME path keeps the document alive.
        ((System.Windows.Input.ICommand)workspace.DuplicateTabCommand).Execute(null);
        WorkspaceTabViewModel second =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.Same(document, second.Canvas);

        // Both requests pending, addressed to the tab about to close.
        document.RequestFocusLanding(second);
        document.RequestFilterFocus(second);
        Assert.NotNull(document.FocusRequest);
        Assert.NotNull(document.FilterFocusRequest);

        ((System.Windows.Input.ICommand)workspace.CloseActiveTabCommand).Execute(null);

        Assert.Same(document, first.Canvas);
        Assert.Null(document.FocusRequest);
        Assert.Null(document.FilterFocusRequest);
        Assert.False(
            document.HoldsPendingRequestsForTests,
            "a surviving document must not hold the closed pane's tab through "
            + "a request nobody can ever deliver.");
    });

    /// <summary>§H TH-6 (H4, H6 row S; IH-17, IH-40): the reopen failure's
    /// banner is core's <c>ReopenFailed</c> sentence rendered with the move
    /// as its message — consumed vocabulary, not host composition — while
    /// the initial-open failure stays host text.</summary>
    [Fact]
    public void TheReopenFailureBannerIsCoresSentence()
    {
        var thrown = new InvalidOperationException("nothing at the new path");
        Assert.Equal(
            CanvasAnnouncer.RenderLabel(new CanvasA11yEvent.CanvasBlocked(
                new CanvasBlockedReason.ReopenFailed(
                    "board.canvas moved to gone.canvas: nothing at the new path"))),
            CanvasPhrase.RetargetAbsent("board.canvas", "gone.canvas", thrown));
        Assert.StartsWith("Canvas could not be reopened.", CanvasPhrase.RetargetAbsent("a", "b", thrown));
        Assert.Equal(
            "This canvas could not be opened: nothing at the new path (board.canvas)",
            CanvasPhrase.OpenFailed("board.canvas", thrown));
    }

    /// <summary>§H TH-6 (IH-40), re-routed by TH-11 (E14, IH-47): the
    /// editor's generic heading miss — and the host-composed block miss —
    /// from a canvas-origin open become core's canvas reason with the
    /// subpath and the file, spoken ONCE as the canvas event through the
    /// shell's announcer (the document may already be retired); a landing
    /// passes through untouched.</summary>
    [Fact]
    public void ACanvasOriginHeadingMissSpeaksTheCanvasReasonOnce()
    {
        var shell = new List<A11yEvent>();
        var anchor = new LinkAnchor("heading", "Missing heading");

        WorkspaceViewModel.RouteCanvasAnchorAnnouncement(
            anchor, "notes/note0.md", new A11yEvent.HeadingNotFound(), shell.Add);
        Assert.Equal(
            new CanvasA11yEvent.CanvasBlocked(
                new CanvasBlockedReason.HeadingNotFound("Missing heading", "note0.md")),
            Assert.IsType<A11yEvent.Canvas>(Assert.Single(shell)).Event);

        shell.Clear();
        var block = new LinkAnchor("block", "abc123");
        WorkspaceViewModel.RouteCanvasAnchorAnnouncement(
            block, "note0.md",
            new A11yEvent.HostComposed("Block abc123 was not found.", A11yPriority.Medium), shell.Add);
        Assert.Equal(
            new CanvasA11yEvent.CanvasBlocked(
                new CanvasBlockedReason.HeadingNotFound("abc123", "note0.md")),
            Assert.IsType<A11yEvent.Canvas>(Assert.Single(shell)).Event);

        shell.Clear();
        WorkspaceViewModel.RouteCanvasAnchorAnnouncement(
            anchor, "note0.md", new A11yEvent.ScrolledToHeading("Found"), shell.Add);
        Assert.IsType<A11yEvent.ScrolledToHeading>(Assert.Single(shell));
    }

    /// <summary>
    /// A pane that still EXISTS but now shows a different canvas is not a
    /// live address for the one it left.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The sweep's first shape asked one question for the whole window —
    /// "is this tab still SOME canvas owner" — and a tab pointed at
    /// another canvas answers yes. Opening a second canvas into the
    /// current tab is the reachable route (`TryOpenItem`'s replace arm,
    /// which attaches and then sweeps), and the canvas the tab left
    /// survives whenever a second pane still shows it. It then went on
    /// holding a request addressed to a tab whose surface renders
    /// something else entirely: undeliverable, and holding the tab's
    /// object graph with it — the same defect the close case fixed, one
    /// step sideways.
    /// </para>
    /// <para>
    /// Ownership is the PAIRING of a tab with a document, so that is what
    /// the predicate asks. The re-raise arms below are what distinguish a
    /// predicate from a one-shot: the same wrong address is dropped again
    /// by the next sweep, and the right one survives it.
    /// </para>
    /// </remarks>
    [Fact]
    public void APaneThatMovedToAnotherCanvasStopsBeingAnAddress() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel moving =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel left =
            Assert.IsType<CanvasDocumentViewModel>(moving.Canvas);

        // A second pane on the SAME canvas, so the one the tab leaves
        // SURVIVES the sweep — otherwise retirement would clear the
        // requests and this fact would be about `Shutdown`.
        ((System.Windows.Input.ICommand)workspace.DuplicateTabCommand).Execute(null);
        WorkspaceTabViewModel staying =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.Same(left, staying.Canvas);
        workspace.ActiveGroup.ActiveTab = moving;

        left.RequestFocusLanding(moving);
        left.RequestFilterFocus(moving);
        CanvasFocusRequest stale =
            Assert.IsType<CanvasFocusRequest>(left.FocusRequest);
        Assert.NotNull(left.FilterFocusRequest);

        // The pane is pointed at a DIFFERENT canvas. The tab is still
        // open, still a canvas tab, still in the group.
        workspace.OpenPath("connected.canvas");
        Assert.NotSame(left, moving.Canvas);
        Assert.IsType<CanvasDocumentViewModel>(moving.Canvas);
        Assert.Same(
            left,
            staying.Canvas);
        Assert.Null(left.FocusRequest);
        Assert.Null(left.FilterFocusRequest);
        Assert.False(
            left.HoldsPendingRequestsForTests,
            "the canvas the pane left is still holding that pane's request — "
            + "the surface showing it now renders a different document, so "
            + "nothing will ever deliver it.");

        // A PREDICATE, not a one-shot: the same wrong address raised
        // again is dropped again by the next sweep.
        left.RequestFocusLanding(moving);
        left.RequestFilterFocus(moving);
        workspace.OpenPath("note0.md", WorkspaceOpenTarget.NewTab);
        ((System.Windows.Input.ICommand)workspace.CloseActiveTabCommand).Execute(null);
        Assert.Null(left.FocusRequest);
        Assert.Null(left.FilterFocusRequest);

        // …and the pane that DID stay keeps its own, through the same
        // sweep that dropped the other two.
        left.RequestFocusLanding(staying);
        left.RequestFilterFocus(staying);
        CanvasFocusRequest live =
            Assert.IsType<CanvasFocusRequest>(left.FocusRequest);
        workspace.OpenPath("note0.md", WorkspaceOpenTarget.NewTab);
        ((System.Windows.Input.ICommand)workspace.CloseActiveTabCommand).Execute(null);
        Assert.Same(live, left.FocusRequest);
        Assert.NotNull(left.FilterFocusRequest);

        // The dropped record arriving late clears NOTHING: completion is
        // by reference identity, and a swept record is not the live one.
        left.CompleteFocusLanding(stale);
        Assert.Same(
            live,
            left.FocusRequest);
    });

    [Fact]
    public void OneDocumentIsSharedByEveryTabOnThePath()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel first =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.True(first.IsCanvas);
        Assert.True(first.IsCanvasVisible);
        // Contract A15's placeholder exclusion: a canvas tab has a real
        // surface, so the "ships in its owning milestone" body is gone.
        Assert.False(first.IsPlaceholder);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(first.Canvas);
        Assert.Equal(CanvasLoadState.Ready, document.State);

        ((System.Windows.Input.ICommand)workspace.DuplicateTabCommand).Execute(null);
        WorkspaceTabViewModel second =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.Same(document, second.Canvas);
        // R-B: one selection object, therefore one selection.
        Assert.Same(document.Selection, second.Canvas!.Selection);
    }

    [Fact]
    public void TheLastTabClosingReleasesTheDocumentAndItsMarks()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel first =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(first.Canvas);
        document.SeatSelectionSilently("question");
        document.ToggleMark();
        Assert.True(document.Selection.IsMarked("question"));

        ((System.Windows.Input.ICommand)workspace.DuplicateTabCommand).Execute(null);
        WorkspaceTabViewModel second =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        ((System.Windows.Input.ICommand)workspace.CloseActiveTabCommand).Execute(null);
        // One tab left: the shared document survives with its marks.
        Assert.Same(document, first.Canvas);
        Assert.True(document.Selection.IsMarked("question"));

        workspace.ActiveGroup.ActiveTab = first;
        ((System.Windows.Input.ICommand)workspace.CloseActiveTabCommand).Execute(null);
        // Shut down: a released document refuses Load, and reopening
        // the path builds a NEW document with no marks.
        document.Load();
        Assert.Equal(CanvasLoadState.Ready, document.State);
        workspace.OpenPath("board.canvas");
        CanvasDocumentViewModel reopened = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        Assert.NotSame(document, reopened);
        Assert.Empty(reopened.Selection.Marked);
        _ = second;
    }

    [Fact]
    public void RenamingRekeysTheRegistryAndCarriesTheSelectionAcross()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel before =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        before.SelectNode("evidence");
        before.SeatSelectionSilently("evidence");
        before.ToggleMark();

        File.Move(
            Path.Combine(_fixture.Root, "board.canvas"),
            Path.Combine(_fixture.Root, "renamed.canvas"));
        workspace.RetargetPath("board.canvas", "renamed.canvas");

        CanvasDocumentViewModel after =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        Assert.NotSame(before, after);
        Assert.Equal("renamed.canvas", after.Path);
        Assert.Equal(CanvasLoadState.Ready, after.State);
        // CD-32: a rename is not a close.
        Assert.Equal("evidence", after.Selection.Selected);
        Assert.True(after.Selection.IsMarked("evidence"));
    }

    [Fact]
    public void ARetargetThatCannotReopenLandsInRetargetAbsentNotFailed()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);

        // The rename is published, but nothing exists at the new path.
        workspace.RetargetPath("board.canvas", "gone.canvas");
        CanvasDocumentViewModel after =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        Assert.Equal(CanvasLoadState.RetargetAbsent, after.State);
        Assert.Contains("board.canvas", after.StateMessage);
        Assert.Contains("gone.canvas", after.StateMessage);
        Assert.True(after.IsReadOnly);
    }

    // --- A3/A4: the load states ------------------------------------------

    [Fact]
    public void ReadyPublishesCoreRowsAndSeatsTheFirstRowSilently()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();

        Assert.Equal(CanvasLoadState.Ready, document.State);
        Assert.Null(document.StateMessage);
        Assert.False(document.IsReadOnly);
        Assert.NotEmpty(document.Outline);
        // Core's reading order, untransformed (R-D).
        Assert.Equal(document.Outline[0].NodeId, document.Selection.Selected);
        // Contract A12: the landing seat says nothing — the focus event
        // reads the row it lands on (t0 §1.5 no-doubling).
        Assert.Empty(_announced);
        document.Shutdown();
    }

    [Fact]
    public void SkippedEntriesStayReadyAndDriveTheBannerNotTheState()
    {
        CanvasDocumentViewModel document = NewDocument("skipped.canvas");
        document.Load();

        // CD-28: entries core preserved but cannot show are WARNINGS.
        Assert.Equal(CanvasLoadState.Ready, document.State);
        Assert.False(document.IsReadOnly);
        Assert.True(document.PreservedItemCount > 0);
        Assert.NotEmpty(document.Outline);
        document.Shutdown();
    }

    [Fact]
    public void TheDegradedBannerIsTheSameRenderTheAnnouncementSpeaks()
    {
        CanvasDocumentViewModel document = NewDocument("skipped.canvas");
        document.Load();
        document.AnnouncerForTests.FlushForTests();

        RenderedAnnouncement spoken = Assert.Single(_announced);
        // Contract A4/CD-3: banner and speech are ONE render, so they
        // cannot drift.
        Assert.Equal(spoken.Text, document.DegradedBannerText);
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasLoadedDegraded(
                    (uint)document.PreservedItemCount))).Text,
            spoken.Text);
        document.Shutdown();
    }

    [Fact]
    public void TwoPanesOnOneDocumentAnnounceTheDegradedLoadOnce()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("skipped.canvas");
        WorkspaceTabViewModel first =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(first.Canvas);
        // A second pane on the same path: the registry hits, so the
        // 0→1 transition happened once (contract A4, CD-29).
        ((System.Windows.Input.ICommand)workspace.SplitRightCommand).Execute(null);
        workspace.OpenPath("skipped.canvas");
        Assert.Same(
            document,
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab).Canvas);

        document.AnnouncerForTests.FlushForTests();
        RenderedAnnouncement spoken = Assert.Single(_announced);
        Assert.Equal(document.DegradedBannerText, spoken.Text);
    }

    [Fact]
    public void AReloadIsAnOpenAndReArmsTheAnnouncement()
    {
        CanvasDocumentViewModel document = NewDocument("skipped.canvas");
        document.Load();
        document.AnnouncerForTests.FlushForTests();
        Assert.Single(_announced);

        document.Load();
        document.AnnouncerForTests.FlushForTests();
        Assert.Equal(2, _announced.Count);
        document.Shutdown();
    }

    [Fact]
    public void AParseFailureIsTheReadOnlyErrorStateWithCoresDetail()
    {
        CanvasDocumentViewModel document = NewDocument("broken.canvas");
        document.Load();

        Assert.Equal(CanvasLoadState.ParseError, document.State);
        Assert.True(document.IsReadOnly);
        // Never a blank pane: the message is core's own ParseFailed
        // detail, and there are no rows to pretend otherwise with.
        Assert.NotNull(document.StateMessage);
        Assert.Empty(document.Outline);
        Assert.Equal(0, document.PreservedItemCount);
        Assert.Null(document.DegradedBannerText);
        // Read-only BY CONSTRUCTION (contract A3): the handle is gone,
        // so a per-node read cannot answer.
        Assert.Empty(document.NeighborsOf("anything"));
        // Nothing is spoken for a parse failure — a "0 unsupported
        // items" sentence would be a lie about a file that produced no
        // rows at all (CD-28).
        Assert.Empty(_announced);
        document.Shutdown();
    }

    [Fact]
    public void AMissingFileIsFailedNotParseError()
    {
        CanvasDocumentViewModel document = NewDocument("no-such.canvas");
        document.Load();

        Assert.Equal(CanvasLoadState.Failed, document.State);
        Assert.NotNull(document.StateMessage);
        Assert.Empty(document.Outline);
        document.Shutdown();
    }

    [Fact]
    public void AnEmptyCanvasCarriesTheOnboardingCopyFromCore()
    {
        CanvasDocumentViewModel document = NewDocument("blank.canvas");
        document.Load();

        Assert.Equal(CanvasLoadState.Ready, document.State);
        Assert.Empty(document.Outline);
        // §E TE-11 (E14's first staged swap): CD-37's tie-breaker
        // INVERTED - the New Card chord is real, so the onboarding
        // event ships with it. 0a-13 LABEL class, core-rendered, with
        // the SPELLED-OUT chords a screen reader actually receives.
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasEmptyOnboarding(
                    "Control Alt T", "Control Shift P"))).Text,
            document.EmptyOnboardingText);
        Assert.Contains(
            "create your first card",
            document.EmptyOnboardingText,
            StringComparison.Ordinal);
        document.Shutdown();
    }

    // --- A12: selection --------------------------------------------------

    [Fact]
    public void MovingSelectionAnnouncesTheCoreRenderedMoveAtTheVerbosity()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        _announced.Clear();

        document.SelectNode("evidence");
        document.AnnouncerForTests.FlushForTests();

        CanvasOutlineRow row = Row(document, "evidence");
        RenderedAnnouncement spoken = _announced[^1];
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasMovedTo(
                    CanvasVerbosity.Standard,
                    row.Kind,
                    row.Title,
                    row.OrdinalN,
                    row.TotalM,
                    row.GroupPath.Length > 0 ? row.GroupPath[^1] : null,
                    row.ConnectionCount,
                    row.ColorName,
                    Marked: false))).Text,
            spoken.Text);
        document.Shutdown();
    }

    [Fact]
    public void ReSelectingTheSameNodeIsSilent()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        document.SelectNode("evidence");
        document.AnnouncerForTests.FlushForTests();
        _announced.Clear();

        document.SelectNode("evidence");
        document.AnnouncerForTests.FlushForTests();
        Assert.Empty(_announced);
        document.Shutdown();
    }

    /// <summary>
    /// CD-4's count rule, pinned on the PURE decision so the coalescer
    /// is not in the way: the entered group's own card count is the
    /// arrived-at row's container size, never the sibling count.
    /// </summary>
    [Fact]
    public void CrossingAGroupBoundaryBuildsTheEntryEventWithTheGroupsOwnCount()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        CanvasOutlineRow inside = Row(document, "question");
        CanvasOutlineRow outside = Row(document, "loose");
        Assert.NotEmpty(inside.GroupPath);
        Assert.Empty(outside.GroupPath);

        Assert.Equal(
            new CanvasA11yEvent.CanvasGroupEntered(inside.GroupPath[^1], inside.TotalM),
            CanvasDocumentViewModel.GroupBoundaryEvent(outside.GroupPath, inside));
        Assert.Equal(
            new CanvasA11yEvent.CanvasGroupLeft(inside.GroupPath[^1]),
            CanvasDocumentViewModel.GroupBoundaryEvent(inside.GroupPath, outside));
        // Same container both times: no boundary crossed, nothing said.
        Assert.Null(
            CanvasDocumentViewModel.GroupBoundaryEvent(
                inside.GroupPath, Row(document, "evidence")));
        document.Shutdown();
    }

    /// <summary>
    /// And what the user actually HEARS when the two are announced
    /// back to back: the boundary and the move share the `navigation`
    /// coalescing class (0a-8), so inside the window the move wins.
    /// The membership list is core's and is not this host's to change,
    /// so both hosts behave identically — the property §W-D protects.
    /// </summary>
    [Fact]
    public void TheMoveSupersedesTheBoundaryInsideTheCoalescingWindow()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        document.SelectNode("loose", announce: false);
        _announced.Clear();

        document.SelectNode("question");
        document.AnnouncerForTests.FlushForTests();

        CanvasOutlineRow row = Row(document, "question");
        RenderedAnnouncement spoken = Assert.Single(_announced);
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasMovedTo(
                    CanvasVerbosity.Standard,
                    row.Kind,
                    row.Title,
                    row.OrdinalN,
                    row.TotalM,
                    row.GroupPath[^1],
                    row.ConnectionCount,
                    row.ColorName,
                    Marked: false))).Text,
            spoken.Text);
        document.Shutdown();
    }

    // --- A13: activation --------------------------------------------------

    [Fact]
    public void ActivatingATextCardPublishesCoresCardText()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();

        // §E TE-11b (E14's second swap, A13): activation asks for
        // the REAL editor through the TE-8 seam - the interim detail
        // retired, and the fact that once pinned it pins the request.
        string? requested = null;
        document.CardEditorRequested += nodeId => requested = nodeId;
        Assert.Equal(
            CanvasActivation.EditorRequested,
            document.Activate(Row(document, "question")));
        Assert.Equal("question", requested);
        Assert.Equal("question", document.LastActivatedNode);
        CanvasCardEditorViewModel editor =
            Assert.IsType<CanvasCardEditorViewModel>(document.OpenCardEditor("question"));
        Assert.Equal("# Core question\nCan it be accessible?", editor.Draft);
        document.Shutdown();
    }

    [Fact]
    public void ActivatingAGroupTellsTheViewToExpand()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        Assert.Equal(
            CanvasActivation.ExpandGroup, document.Activate(Row(document, "grp")));
        document.Shutdown();
    }

    [Fact]
    public void ActivatingAFileCardOpensTheNoteAtTheSubpathAnchor()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        (string Path, LinkAnchor? Anchor)? opened = null;
        document.OpenFileCardFromSurface = (path, anchor) =>
        {
            opened = (path, anchor);
            return true;
        };

        Assert.Equal(
            CanvasActivation.Navigated, document.Activate(Row(document, "note")));
        Assert.Equal("note0.md", opened!.Value.Path);
        // The W3-5 anchor resolution: `#Heading` lands at the heading,
        // not the note top (contract A13).
        Assert.Equal("heading", opened.Value.Anchor!.Kind);
        Assert.Equal("Note 0", opened.Value.Anchor.Text);
        Assert.Equal("note", document.LastActivatedNode);
        document.Shutdown();
    }

    [Fact]
    public void ActivatingALinkCardGoesThroughTheAllowlistAndSpeaksTheVocabulary()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        _announced.Clear();
        string? launched = null;
        document.OpenExternalLinkFromSurface = target =>
        {
            launched = target;
            return true;
        };

        Assert.Equal(CanvasActivation.Opened, document.Activate(Row(document, "link")));
        Assert.Equal("https://example.org/spec", launched);
        document.AnnouncerForTests.FlushForTests();
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasOpened(
                    Row(document, "link").Title, CanvasOpenTarget.Browser))).Text,
            _announced[^1].Text);
        document.Shutdown();
    }

    [Fact]
    public void ALinkOutsideTheAllowlistIsRefusedWithTheVocabularysReason()
    {
        File.WriteAllText(
            Path.Combine(_fixture.Root, "hostile.canvas"),
            """
            {"nodes":[{"id":"js","type":"link","url":"javascript:alert(1)","x":0,"y":0,"width":10,"height":10}],"edges":[]}
            """);
        CanvasDocumentViewModel document = NewDocument("hostile.canvas");
        document.Load();
        _announced.Clear();
        bool launched = false;
        document.OpenExternalLinkFromSurface = _ =>
        {
            launched = true;
            return true;
        };

        Assert.Equal(CanvasActivation.Refused, document.Activate(Row(document, "js")));
        Assert.False(launched);
        document.AnnouncerForTests.FlushForTests();
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasBlocked(
                    new CanvasBlockedReason.NotAUrl()))).Text,
            _announced[^1].Text);
        document.Shutdown();
    }

    [Fact]
    public void AFileCardWithNoVaultTargetSaysSoAndStaysNavigable()
    {
        File.WriteAllText(
            Path.Combine(_fixture.Root, "absent.canvas"),
            """
            {"nodes":[{"id":"gone","type":"file","file":"nowhere/missing.md","x":0,"y":0,"width":10,"height":10}],"edges":[]}
            """);
        CanvasDocumentViewModel document = NewDocument("absent.canvas");
        document.Load();
        _announced.Clear();
        bool navigated = false;
        document.OpenFileCardFromSurface = (_, _) =>
        {
            navigated = true;
            return true;
        };

        Assert.Equal(CanvasActivation.Refused, document.Activate(Row(document, "gone")));
        Assert.False(navigated);
        document.AnnouncerForTests.FlushForTests();
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasFileNotFound("nowhere/missing.md"))).Text,
            _announced[^1].Text);
        // t0 §5: the row is still there to select.
        document.SelectNode("gone");
        Assert.Equal("gone", document.Selection.Selected);
        document.Shutdown();
    }

    // --- A11: connections --------------------------------------------------

    [Fact]
    public void FollowingAConnectionSelectsTheOtherCardAndNarratesTheMove()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        document.SelectNode("question", announce: false);
        CanvasNeighbor neighbor = Assert.Single(document.NeighborsOf("question"));
        _announced.Clear();

        document.FollowConnection(neighbor);
        document.AnnouncerForTests.FlushForTests();
        Assert.Equal("evidence", document.Selection.Selected);
        Assert.NotEmpty(_announced);
        document.Shutdown();
    }

    // --- A8–A14: the outline projection ------------------------------------

    [Fact]
    public void TheOutlineNestsCoresDepthAndNamesRowsFromCoresParts() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var view = new CanvasOutlineView { Model = document };

        // The group is a root; its members are its children (0b-8's
        // tree, projected — no host containment math).
        CanvasOutlineRowViewModel group =
            Assert.Single(view.RootsForTests, row => row.Id == "grp");
        Assert.True(group.IsGroup);
        Assert.Contains(group.Children, child => child.Id == "question");
        Assert.DoesNotContain(view.RootsForTests, row => row.Id == "question");
        Assert.Contains(view.RootsForTests, row => row.Id == "loose");

        CanvasOutlineRow row = Row(document, "question");
        // Contract A9: core's kind word + core's speakable_name.
        Assert.Equal(
            CanvasPhrase.CardReference(row.Kind, row.SpeakableName),
            Assert.Single(group.Children, child => child.Id == "question").Name);
        // Contract A10: the t0 §3 inspectability slot.
        Assert.Equal(
            CanvasPhrase.RowStatus(
                row.OrdinalN, row.TotalM, row.GroupPath[^1], row.ColorName, marked: false),
            Assert.Single(group.Children, child => child.Id == "question").Status);
        Assert.Equal(
            CanvasPhrase.ActivationHint("text"),
            Assert.Single(group.Children, child => child.Id == "question").Hint);
        document.Shutdown();
    });

    /// <summary>#1955 (C-61, marksrow): a republish under the keys rebuilds
    /// every row, and the seated row's new container takes the keys while
    /// its style is applied, its TwoWay IsSelected before its Name. A screen
    /// reader reads the row at that moment, and NVDA spoke the row's type
    /// name in place of its own. The name the row's item peer gives as the
    /// rebuilt container takes the keys is the row's Name.</summary>
    [Fact]
    public void ARowRebuiltUnderTheKeysReadsItsNameAsItTakesThem() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var view = new CanvasOutlineView { Model = document };
        using var host = Host(view);
        document.SeatSelectionSilently("loose");
        host.UpdateLayout();
        TreeView tree = view.TreeForTests;
        CanvasOutlineRowViewModel seated =
            Assert.Single(view.RootsForTests, row => row.Id == "loose");
        var container = Assert.IsAssignableFrom<TreeViewItem>(
            tree.ItemContainerGenerator.ContainerFromItem(seated));
        Assert.True(container.Focus(), "premise: the seated row took the keys.");

        var heard = new List<string>();
        tree.AddHandler(
            System.Windows.Input.Keyboard.GotKeyboardFocusEvent,
            new System.Windows.Input.KeyboardFocusChangedEventHandler((_, e) =>
            {
                if (e.NewFocus is TreeViewItem { DataContext: CanvasOutlineRowViewModel row }
                    && row.Id == "loose"
                    && !ReferenceEquals(row, seated))
                {
                    heard.Add(ItemPeerName(tree, row));
                }
            }),
            handledEventsToo: true);

        // A reload republishes every row and keeps a seat that survived
        // (A12): the rebuild a commit makes, without the commit.
        document.Load();
        host.UpdateLayout();

        Assert.Equal("loose", document.Selection.Selected);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => heard.Count > 0),
            "premise: the rebuilt seat never took the keys.");
        CanvasOutlineRowViewModel rebuilt =
            Assert.Single(view.RootsForTests, row => row.Id == "loose");
        Assert.NotSame(seated, rebuilt);
        Assert.Equal(rebuilt.Name, heard[0]);
        document.Shutdown();
    });

    /// <summary>#1955: WPF reads a row's item where its container gives no
    /// name: a row rebuilt under the keys before its container's Name is
    /// applied, and a row a republish removed. Every row, a group, its
    /// members and the selected card's connection rows, reads its own Name
    /// there, never its type's.</summary>
    [Fact]
    public void EveryOutlineRowReadsItsNameWhereWpfReadsTheItem() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var view = new CanvasOutlineView { Model = document };
        document.SelectNode("question");

        var rows = new List<CanvasOutlineRowViewModel>();
        void Walk(IEnumerable<CanvasOutlineRowViewModel> level)
        {
            foreach (CanvasOutlineRowViewModel row in level)
            {
                rows.Add(row);
                Walk(row.Children);
            }
        }
        Walk(view.RootsForTests);

        Assert.Contains(rows, row => row.IsGroup);
        Assert.Contains(rows, row => row.IsConnection);
        Assert.All(rows, row => Assert.Equal(row.Name, row.ToString()));
        document.Shutdown();
    });

    /// <summary>The name a screen reader reads for a row: its item peer's,
    /// which is the container's Name when the container has one, and the
    /// item's text when it has none.</summary>
    private static string ItemPeerName(TreeView tree, CanvasOutlineRowViewModel row) =>
        (UIElementAutomationPeer.CreatePeerForElement(tree)?.GetChildren() ?? [])
            .OfType<ItemAutomationPeer>()
            .FirstOrDefault(peer => ReferenceEquals(peer.Item, row))
            ?.GetName()
        ?? "(the tree's peer lists no item peer for the row)";

    /// <summary>§G TG-7 (G1, the journey's finding): a mark toggle is a
    /// marks-only publication — no row changes, no OutlinePublished —
    /// so the outline refreshes the SAME row's ItemStatus in place:
    /// ", marked" arrives and leaves on the row a reader is standing
    /// on, its identity kept.</summary>
    [Fact]
    public void AMarkToggleRefreshesTheRowsStatusInPlace() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var view = new CanvasOutlineView { Model = document };
        CanvasOutlineRowViewModel group =
            Assert.Single(view.RootsForTests, row => row.Id == "grp");
        CanvasOutlineRowViewModel question =
            Assert.Single(group.Children, child => child.Id == "question");
        CanvasOutlineRow row = Row(document, "question");
        string unmarked = CanvasPhrase.RowStatus(
            row.OrdinalN, row.TotalM, row.GroupPath[^1], row.ColorName, marked: false);
        Assert.Equal(unmarked, question.Status);
        document.SeatSelectionSilently("question");

        document.ToggleMark();

        Assert.Equal(
            CanvasPhrase.RowStatus(
                row.OrdinalN, row.TotalM, row.GroupPath[^1], row.ColorName, marked: true),
            question.Status);
        Assert.Same(
            question,
            Assert.Single(
                Assert.Single(view.RootsForTests, r => r.Id == "grp").Children,
                child => child.Id == "question"));

        document.ToggleMark();

        Assert.Equal(unmarked, question.Status);
        document.Shutdown();
    });

    [Fact]
    public void TheSelectedCardsConnectionRowsAreCoreRenderedAndComeFirst() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var view = new CanvasOutlineView { Model = document };
        document.SelectNode("question");

        CanvasOutlineRowViewModel group =
            Assert.Single(view.RootsForTests, row => row.Id == "grp");
        CanvasOutlineRowViewModel question =
            Assert.Single(group.Children, child => child.Id == "question");
        CanvasOutlineRowViewModel connection = question.Children[0];
        Assert.True(connection.IsConnection);
        Assert.True(question.IsExpanded);
        CanvasNeighbor neighbor = Assert.Single(document.NeighborsOf("question"));
        // CD-14: the row reads the SAME traversal event the navigator
        // speaks — one render, no second composition.
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasConnectionTraversed(
                    neighbor.Direction,
                    Row(document, neighbor.OtherNode).Kind,
                    neighbor.OtherTitle,
                    neighbor.Label))).Text,
            connection.Name);

        // Moving selection away takes the rows with it.
        document.SelectNode("evidence");
        Assert.DoesNotContain(question.Children, child => child.IsConnection);
        document.Shutdown();
    });

    /// <summary>
    /// Contract A11: a connection row is a READING position, not canvas
    /// selection state. Arrowing onto one must leave the model alone —
    /// following there rebuilt the selected card's children out from
    /// under the cursor, so the direction phrase a screen reader was
    /// about to speak was gone before it spoke it, and the row could
    /// never be read at all. Invoke and Enter are the follow path
    /// (mac's `returnOpensRow` split).
    /// </summary>
    [Fact]
    public void ArrowingOntoAConnectionRowLeavesItReadable() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using var host = Host(surface);
        CanvasOutlineView view = surface.OutlineForTests;

        document.SelectNode("question");
        host.UpdateLayout();
        CanvasOutlineRowViewModel group =
            Assert.Single(view.RootsForTests, row => row.Id == "grp");
        CanvasOutlineRowViewModel question =
            Assert.Single(group.Children, child => child.Id == "question");
        CanvasOutlineRowViewModel connection = question.Children[0];
        Assert.True(connection.IsConnection);
        string name = connection.Name;
        Assert.NotEmpty(name);
        // Drain the move that seated the selection BEFORE clearing:
        // clearing the recorder does not empty the coalescer, and its
        // pending navigation line would land in the middle of the
        // assertion below and read as an arrow-key announcement.
        document.AnnouncerForTests.FlushForTests();
        _announced.Clear();

        // The arrow key's effect: the tree selects the row.
        connection.IsSelected = true;
        host.UpdateLayout();

        // The row is still there, still under the same card, still
        // carrying the direction phrase a reader is about to speak.
        Assert.Same(connection, question.Children[0]);
        Assert.Equal(name, connection.Name);
        Assert.Equal(
            CanvasPhrase.ConnectionStatus(1, document.NeighborsOf("question").Count),
            connection.Status);
        // The canvas selection did not move, and nothing was said.
        Assert.Equal("question", document.Selection.Selected);
        document.AnnouncerForTests.FlushForTests();
        Assert.Empty(_announced);

        // Invoke IS the follow path, and it does move.
        connection.RaiseActivate();
        document.AnnouncerForTests.FlushForTests();
        Assert.Equal("evidence", document.Selection.Selected);
        Assert.NotEmpty(_announced);
        document.Shutdown();
    });

    [Fact]
    public void SelectionFlowsBothWaysWithoutAnEcho() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        // A LAID-OUT tree, so the containers exist and the real
        // binding → container → SelectedItemChanged path runs.
        using var host = Host(surface);
        CanvasOutlineView view = surface.OutlineForTests;
        CanvasOutlineRowViewModel group =
            Assert.Single(view.RootsForTests, row => row.Id == "grp");
        CanvasOutlineRowViewModel evidence =
            Assert.Single(group.Children, child => child.Id == "evidence");
        CanvasOutlineRowViewModel loose =
            Assert.Single(view.RootsForTests, row => row.Id == "loose");

        // Model → view.
        _announced.Clear();
        document.SelectNode("evidence");
        Assert.True(evidence.IsSelected);
        document.AnnouncerForTests.FlushForTests();
        int afterModelMove = _announced.Count;
        Assert.True(afterModelMove > 0);

        // View → model: one move announced, not two — the model's
        // re-seat must not echo back through the tree (contract A12).
        loose.IsSelected = true;
        host.UpdateLayout();
        document.AnnouncerForTests.FlushForTests();
        Assert.Equal("loose", document.Selection.Selected);
        Assert.Equal(afterModelMove + 1, _announced.Count);
        document.Shutdown();
    });

    [Fact]
    public void TheOutlineTreeIsVirtualizedTheUiaSafeWay() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var view = new CanvasOutlineView { Model = document };

        Assert.True(VirtualizingStackPanel.GetIsVirtualizing(view.TreeForTests));
        // W4-1's UIA-safe setting: Recycling re-uses one automation peer
        // for different rows (contract A8).
        Assert.Equal(
            VirtualizationMode.Standard,
            VirtualizingStackPanel.GetVirtualizationMode(view.TreeForTests));
        document.Shutdown();
    });

    /// <summary>
    /// Contract A8's UIA surface, read the way ASSISTIVE TECHNOLOGY reads
    /// it: down <c>treePeer.GetChildren()</c> to the row peers that are
    /// actually projected into the UIA tree, asserting every pattern on
    /// those — Tree/TreeItem, ExpandCollapse and SelectionItem from WPF,
    /// and Invoke from <c>CanvasOutlineRowDataPeer</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The previous version of this fact interrogated the CONTAINER peer
    /// (<c>CreatePeerForElement(container)</c>) and passed for three
    /// rounds while the shipped surface was broken. WPF projects each row
    /// as a <c>TreeViewDataItemAutomationPeer</c>, which implements
    /// SelectionItem/ExpandCollapse itself and does NOT forward a custom
    /// Invoke, so a screen reader saw <c>invoke=NULL</c> on every row
    /// while this test read a peer no client ever sees.
    /// </para>
    /// <para>
    /// That is the supplies-its-own-mechanism false-green class, FOURTH
    /// instance in this PR, and the reason it survived codex round 6's
    /// verdict is that the journey which would have caught it had never
    /// once run past its fixture lookup. The rule this restates: assert on
    /// the surface the consumer reads, not the object you constructed.
    /// Mutation-verified — reverting either <c>CreateItemAutomationPeer</c>
    /// override fails this on <c>invoke=NULL</c>.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheTreeItemsCarryTreeSelectionItemExpandCollapseAndInvoke() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using var host = Host(surface);
        CanvasOutlineView view = surface.OutlineForTests;

        AutomationPeer treePeer = Assert.IsAssignableFrom<AutomationPeer>(
            UIElementAutomationPeer.CreatePeerForElement(view.TreeForTests));
        Assert.Equal(AutomationControlType.Tree, treePeer.GetAutomationControlType());
        Assert.Equal(CanvasPhrase.OutlineName, treePeer.GetName());

        // The PRODUCTION topology: what a UIA client walks.
        List<AutomationPeer> rowPeers = treePeer.GetChildren() ?? [];
        Assert.NotEmpty(rowPeers);

        CanvasOutlineRowViewModel group =
            Assert.Single(view.RootsForTests, row => row.Id == "grp");
        AutomationPeer groupPeer = Assert.Single(
            rowPeers, peer => peer.GetName() == group.Name);

        // Every row peer a client sees is the data-item peer, not the
        // container peer — pinning the topology itself, so a refactor
        // that reverts to container peers is caught here and not by a
        // screen-reader user.
        Assert.All(
            rowPeers,
            peer => Assert.IsType<CanvasOutlineRowDataPeer>(peer));

        Assert.Equal(AutomationControlType.TreeItem, groupPeer.GetAutomationControlType());
        Assert.Equal(group.Status, groupPeer.GetItemStatus());
        Assert.Equal(group.Hint, groupPeer.GetHelpText());
        Assert.NotNull(groupPeer.GetPattern(PatternInterface.ExpandCollapse));
        Assert.NotNull(groupPeer.GetPattern(PatternInterface.SelectionItem));
        // The one WPF gives neither the container nor the data peer.
        var invoke = Assert.IsAssignableFrom<IInvokeProvider>(
            groupPeer.GetPattern(PatternInterface.Invoke));

        // And it really activates: Invoke on a group expands it.
        group.IsExpanded = false;
        invoke.Invoke();
        Assert.True(group.IsExpanded);

        // NESTED rows are projected by the ITEM peer, so they need the
        // same override one level down — the half of the fix a top-level
        // assertion alone would miss. The group's peer children also
        // include its template's expander ToggleButton, so the ROW peers
        // are selected by type rather than by position.
        group.IsExpanded = true;
        surface.UpdateLayout();
        List<CanvasOutlineRowDataPeer> nestedRows =
            (groupPeer.GetChildren() ?? [])
                .OfType<CanvasOutlineRowDataPeer>()
                .ToList();
        Assert.NotEmpty(nestedRows);
        Assert.All(
            nestedRows,
            row => Assert.IsAssignableFrom<IInvokeProvider>(
                row.GetPattern(PatternInterface.Invoke)));

        document.Shutdown();
    });

    /// <summary>
    /// Contract A14 end to end, through the PRODUCTION trigger: opening
    /// a canvas from the workspace lands keyboard focus on a realized
    /// outline row, and coming back from an activated card lands on
    /// THAT row (WCAG 2.4.3).
    /// </summary>
    /// <remarks>
    /// This fact used to call <c>FocusLandingRow()</c> itself, which is
    /// manufacturing the delivery it claims to observe: it would have
    /// passed with every open site's focus call deleted. It drives
    /// <c>OpenPath</c> now — the real user route — with MainWindow's own
    /// subscriber attached, so the two focus authorities actually
    /// compete. Mutation-verified: removing the funnel's canvas request
    /// fails it.
    /// </remarks>
    [Fact]
    public void OpeningACanvasFromTheWorkspaceLandsFocusOnARealizedRow() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        using var host = new FocusHarness(workspace);
        workspace.OpenPath("board.canvas");
        host.Pump();

        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        // Delivered: the request is consumed and focus is on a row.
        Assert.Null(document.FocusRequest);
        CanvasOutlineRowViewModel landed = Assert.IsType<CanvasOutlineRowViewModel>(
            host.FocusedRow());
        Assert.Equal(document.Outline[0].NodeId, landed.Id);
        Assert.Equal(document.Outline[0].NodeId, document.Selection.Selected);
        // The pane-focus event DID fire, so the canvas keeping focus is
        // not an artefact of the competing authority never being invoked.
        Assert.NotEmpty(host.PaneFocusRequests);

        // WCAG 2.4.3: activating a card records the row; coming back
        // through the same funnel lands on it, not the top.
        document.OpenFileCardFromSurface = (_, _) => true;
        _ = document.Activate(Row(document, "note"));
        workspace.RequestActiveEditorFocus();
        host.Pump();
        Assert.Null(document.FocusRequest);
        CanvasOutlineRowViewModel restored = Assert.IsType<CanvasOutlineRowViewModel>(
            host.FocusedRow());
        Assert.Equal("note", restored.Id);
    });

    /// <summary>
    /// The request is STATE, so a surface that mounts LATE still gets
    /// it: the edge-triggered version delivered to whoever happened to
    /// be subscribed at the instant, and a view created afterwards never
    /// heard it at all.
    /// </summary>
    [Fact]
    public void AFocusRequestSurvivesUntilASurfaceCanActuallyDeliverIt() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);

        // Asked for before any surface exists at all.
        document.RequestFocusLanding(tab);
        Assert.NotNull(document.FocusRequest);

        var surface = new CanvasSurfaceView { DataContext = tab, Model = document };
        using var host = Host(surface);

        // Mounting delivered it.
        Assert.Null(document.FocusRequest);
        Assert.NotNull(FocusedRow(host));
    });

    /// <summary>
    /// A row whose container is virtualized away is REALIZED before
    /// focus goes to it, and an unrealizable one does not consume the
    /// request. <c>_tree.Focus()</c> used to stand in for both,
    /// reporting success while the row was never reached.
    /// </summary>
    [Fact]
    public void FocusRealizesADeeplyVirtualizedRowRatherThanFakingIt() => RunSta(() =>
    {
        File.Copy(
            Path.Combine(
                SourceText.RepoRoot(), "crates", "slate-core", "tests", "fixtures",
                "canvas", "large_2000.canvas"),
            Path.Combine(_fixture.Root, "large.canvas"),
            overwrite: true);
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("large.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        var surface = new CanvasSurfaceView { DataContext = tab, Model = document };
        using var host = Host(surface);

        // A row far past the first viewport — its container cannot
        // already exist under virtualization.
        string deep = document.Outline[^1].NodeId;
        document.RequestFocusLanding(tab, deep);
        host.UpdateLayout();

        Assert.Null(document.FocusRequest);
        CanvasOutlineRowViewModel landed = Assert.IsType<CanvasOutlineRowViewModel>(
            FocusedRow(host));
        Assert.Equal(deep, landed.Id);
    });

    /// <summary>
    /// A request naming a row this document does not have falls back to
    /// the document's own answer rather than being consumed by nothing.
    /// </summary>
    [Fact]
    public void AFocusRequestForAnUnknownRowFallsBackToTheFirst() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        var surface = new CanvasSurfaceView { DataContext = tab, Model = document };
        using var host = Host(surface);

        document.RequestFocusLanding(tab, "no-such-node");
        host.UpdateLayout();
        Assert.Null(document.FocusRequest);
        Assert.Equal(
            document.Outline[0].NodeId,
            Assert.IsType<CanvasOutlineRowViewModel>(FocusedRow(host)).Id);
    });

    /// <summary>
    /// A window hosting the active tab's canvas surface AND MainWindow's
    /// own focus subscriber, so the two authorities compete exactly as
    /// they do in the app (contract A14).
    /// </summary>
    private sealed class FocusHarness : IDisposable
    {
        private readonly Window _window;
        private readonly ContentControl _content;
        private readonly WorkspaceViewModel _workspace;
        private readonly List<WorkspaceGroupViewModel> _paneFocusRequests = [];

        internal FocusHarness(WorkspaceViewModel workspace)
        {
            _workspace = workspace;
            _content = new ContentControl();
            _window = new Window
            {
                Content = _content,
                Width = 900,
                Height = 700,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            _window.Show();
            // MainWindow's subscriber. Recording the call proves only
            // that the workspace RAISED it — that the canvas keeping
            // focus is not an artefact of the event never firing. What
            // the production handler then does with a canvas tab is a
            // source fact
            // (`TheEditorPaneFocusFallbackStandsAsideForACanvasTab`),
            // because MainWindow is not reachable from this project.
            workspace.EditorPaneFocusRequested += OnPaneFocusRequested;
        }

        internal IReadOnlyList<WorkspaceGroupViewModel> PaneFocusRequests =>
            _paneFocusRequests;

        private void OnPaneFocusRequested(object? sender, WorkspaceGroupViewModel group) =>
            _paneFocusRequests.Add(group);

        /// <summary>Mount the active tab's canvas surface the way the
        /// tab template does — DataContext is the tab.</summary>
        internal void Pump()
        {
            WorkspaceTabViewModel? tab = _workspace.ActiveGroup.ActiveTab;
            if (_content.Content is not CanvasSurfaceView surface
                || !ReferenceEquals(surface.DataContext, tab))
            {
                surface = new CanvasSurfaceView { DataContext = tab, Model = tab?.Canvas };
                _content.Content = surface;
            }
            else
            {
                surface.Model = tab?.Canvas;
            }
            _window.UpdateLayout();
            // Drain Loaded/Render-priority work: a surface added to a
            // shown window is Loaded asynchronously, and the delivery
            // retries on that. The app's dispatcher does this by
            // running; a test has to ask.
            DrainDispatcher();
        }

        /// <summary>Run everything queued at Loaded priority or
        /// above — the pass the app gets for free.</summary>
        private static void DrainDispatcher()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            _ = System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                () => frame.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        internal CanvasOutlineRowViewModel? FocusedRow() =>
            (System.Windows.Input.FocusManager.GetFocusedElement(_window)
                as FrameworkElement)?.DataContext as CanvasOutlineRowViewModel;

        public void Dispose()
        {
            _workspace.EditorPaneFocusRequested -= OnPaneFocusRequested;
            _window.Close();
        }
    }

    /// <summary>
    /// An unrealizable container does NOT consume the request. This is
    /// the property the old <c>_tree.Focus()</c> fallback destroyed: it
    /// reported success, the request was cleared, focus sat on the tree,
    /// and the row was never read — with nothing left to retry.
    /// </summary>
    /// <remarks>
    /// Driven on a view that has a model and rows but no visual tree, so
    /// no container can exist. Mutation-verified: restoring the fallback
    /// makes this return the row.
    /// </remarks>
    [Fact]
    public void AnUnrealizableRowIsNotReportedAsDelivered() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        // Never hosted: the generator has produced nothing.
        var view = new CanvasOutlineView { Model = document };
        Assert.NotEmpty(view.RootsForTests);

        Assert.Null(view.DeliverFocus(document.Outline[0].NodeId));
        document.Shutdown();
    });

    /// <summary>
    /// And the surface leaves the request PENDING when delivery fails,
    /// so the next realization can still deliver it.
    /// </summary>
    [Fact]
    public void AFailedDeliveryLeavesTheRequestPendingForTheNextTry() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);

        // A surface that is not in any window: IsVisible is false, so
        // nothing can be delivered.
        var offscreen = new CanvasSurfaceView { DataContext = tab, Model = document };
        document.RequestFocusLanding(tab);
        Assert.NotNull(document.FocusRequest);
        _ = offscreen;

        // A surface that IS hosted delivers the same still-pending
        // request.
        var hosted = new CanvasSurfaceView { DataContext = tab, Model = document };
        using var host = Host(hosted);
        Assert.Null(document.FocusRequest);
        Assert.NotNull(FocusedRow(host));
    });

    /// <summary>The LOGICAL focus target's row — keyboard focus needs
    /// an activated window, which a headless unit lane cannot promise;
    /// logical focus is what <c>UIElement.Focus</c> sets either
    /// way.</summary>
    private static CanvasOutlineRowViewModel? FocusedRow(HostedWindow host) =>
        (host.FocusedElement() as FrameworkElement)?.DataContext
            as CanvasOutlineRowViewModel;

    [Fact]
    public void TheSurfaceRendersTheStateRegionsAndHidesTheTreeWhenThereIsNoTree() =>
        RunSta(() =>
        {
            CanvasDocumentViewModel broken = NewDocument("broken.canvas");
            broken.Load();
            var surface = new CanvasSurfaceView { Model = broken };
            Assert.Equal(Visibility.Collapsed, surface.OutlineForTests.Visibility);
            Assert.Equal(Visibility.Collapsed, surface.WarningRowsForTests.Visibility);
            broken.Shutdown();

            CanvasDocumentViewModel skipped = NewDocument("skipped.canvas");
            skipped.Load();
            surface.Model = skipped;
            Assert.Equal(Visibility.Visible, surface.OutlineForTests.Visibility);
            Assert.Equal(Visibility.Visible, surface.DegradedBannerForTests.Visibility);
            Assert.Equal(skipped.DegradedBannerText, surface.DegradedBannerForTests.Text);
            // t0 §5's focusable detail rows: EVERY warning, which is
            // wider than the banner's skipped-entry count on purpose.
            Assert.Equal(Visibility.Visible, surface.WarningRowsForTests.Visibility);
            Assert.Equal(
                skipped.Warnings.Count,
                surface.WarningRowsForTests.ItemsSource.Cast<object>().Count());
            Assert.True(skipped.Warnings.Count >= skipped.PreservedItemCount);
            skipped.Shutdown();

            CanvasDocumentViewModel blank = NewDocument("blank.canvas");
            blank.Load();
            surface.Model = blank;
            Assert.Equal(Visibility.Visible, surface.OnboardingForTests.Visibility);
            Assert.Equal(blank.EmptyOnboardingText, surface.OnboardingForTests.Text);
            // The onboarding region is reachable by keyboard, not decor.
            Assert.True(surface.OnboardingForTests.Focusable);
            blank.Shutdown();
        });

    [Fact]
    public void TheSurfaceSwitcherIsNamedAndAllThreeArmsAreLive() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };

        // §D TD-6 shipped the visual, so every arm is live and the
        // ships-later hint is GONE — a help text promising a later
        // slice on an enabled control would be the stale claim the
        // enablement census exists to catch.
        Assert.True(surface.TableChoiceForTests.IsEnabled);
        Assert.True(surface.VisualChoiceForTests.IsEnabled);
        Assert.Equal(
            string.Empty,
            System.Windows.Automation.AutomationProperties.GetHelpText(
                surface.VisualChoiceForTests) ?? string.Empty);
        document.Shutdown();
    });

    // --- A15: persistence ---------------------------------------------------

    [Fact]
    public void TheActiveSurfaceTokenRoundTripsAndOutlineStaysAbsent()
    {
        using (WorkspaceViewModel workspace = NewWorkspace())
        {
            workspace.OpenPath("board.canvas");
            WorkspaceTabViewModel tab =
                Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
            CanvasDocumentViewModel document =
                Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
            // Outline is the ABSENT default (the mac sparse-map shape).
            Assert.Null(tab.ActiveCanvasSurface);

            document.ShowSurface(CanvasSurfaceKind.Table);
            Assert.Equal("table", tab.ActiveCanvasSurface);
        }

        string persisted = File.ReadAllText(
            Path.Combine(_fixture.Root, ".slate", "workspace.json"));
        Assert.Contains("\"activeCanvasSurface\": \"table\"", persisted);

        using WorkspaceViewModel restored = NewWorkspace();
        WorkspaceTabViewModel restoredTab = Assert.Single(
            restored.Groups.SelectMany(group => group.Tabs), tab => tab.IsCanvas);
        Assert.Equal("table", restoredTab.ActiveCanvasSurface);
        Assert.Equal(
            CanvasSurfaceKind.Table, restoredTab.Canvas!.Selection.ActiveSurface);

        // Back to outline: the key leaves the file entirely.
        restoredTab.Canvas.ShowSurface(CanvasSurfaceKind.Outline);
        Assert.Null(restoredTab.ActiveCanvasSurface);
        Assert.DoesNotContain(
            "activeCanvasSurface",
            File.ReadAllText(Path.Combine(_fixture.Root, ".slate", "workspace.json")));
    }

    [Fact]
    public void AnUnrecognizedSurfaceTokenStillCollapsesToOutline()
    {
        // The forward-compat drop the spec asks PR A to keep passing:
        // the writer only ever emits "table"/"visual", so anything else
        // a future build wrote reads back as the outline default.
        Directory.CreateDirectory(Path.Combine(_fixture.Root, ".slate"));
        var id = Guid.NewGuid();
        var group = Guid.NewGuid();
        File.WriteAllText(
            Path.Combine(_fixture.Root, ".slate", "workspace.json"),
            "{\"version\":1,\"activeGroup\":\"" + group + "\","
            + "\"activeLeaf\":\"outline\","
            + "\"root\":{\"kind\":\"group\",\"id\":\"" + group + "\","
            + "\"activeTab\":\"" + id + "\",\"tabs\":["
            + "{\"id\":\"" + id + "\","
            + "\"item\":{\"kind\":\"canvas\",\"path\":\"board.canvas\"},"
            + "\"activeCanvasSurface\":\"hologram\"}]}}");

        using WorkspaceViewModel workspace = NewWorkspace();
        WorkspaceTabViewModel tab = Assert.Single(
            workspace.Groups.SelectMany(candidate => candidate.Tabs));
        Assert.True(tab.IsCanvas);
        Assert.Null(tab.ActiveCanvasSurface);
        Assert.Equal(CanvasSurfaceKind.Outline, tab.Canvas!.Selection.ActiveSurface);
    }

    // --- A19: the close gate ------------------------------------------------

    [Fact]
    public void ClosingACanvasTabNeverConsultsTheDirtyCloseGate()
    {
        bool consulted = false;
        using var workspace = new WorkspaceViewModel(
            _session,
            _fixture.Root,
            () => [],
            _ => { },
            dirtyCloseDecision: _ =>
            {
                consulted = true;
                return WorkspaceDirtyNavigationDecision.Cancel;
            },
            startInteractionBackgroundWork: false,
            announceRendered: _announced.Add);
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.False(tab.IsDirty);

        ((System.Windows.Input.ICommand)workspace.CloseActiveTabCommand).Execute(null);
        Assert.False(consulted);
        Assert.Empty(workspace.ActiveGroup.Tabs);
    }

    // --- A18: the three surface commands ------------------------------------

    /// <summary>
    /// All three register so the palette lists the whole switcher from
    /// this slice; the one whose projection has not shipped resolves to
    /// a command whose CanExecute is false, so the registrar answers its
    /// canonical unavailable sentence rather than a per-PR string
    /// (contract A18).
    /// </summary>
    /// <remarks>
    /// Renamed in W6-1 PR B: `showTable` shipped its projection there
    /// and is enabled from that slice on (contract B10), so the shape
    /// this fact pins is now one unshipped arm, not two.
    /// `ShowTableIsEnabledAndDrivesTheOneSurfaceSwitch` in
    /// <c>CanvasTableTests</c> owns the other half.
    /// </remarks>
    [Fact]
    public void ShowVisualIsEnabledAndDrivesTheSurfaceSwitch()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        var host = new CanvasCommandHost(workspace);

        foreach (string id in new[]
        {
            Commands.ChordTable.Ids.CanvasShowOutline,
            Commands.ChordTable.Ids.CanvasShowTable,
            Commands.ChordTable.Ids.CanvasShowVisual,
        })
        {
            Commands.ChordTableEntry row = Assert.IsType<Commands.ChordTableEntry>(
                Commands.ChordTable.Find(id));
            Assert.True(row.IsRegistered, $"{id} must be a registered row");
            Assert.Equal(CommandSection.Canvas, row.Section);
            // No chord in PR A: the switcher is a visible control and
            // the palette is always a path (rule R1), so Reg's own rule
            // gives the row ChordScope.None.
            Assert.Null(row.WindowsChord);
            Assert.Equal(Commands.ChordScope.None, row.Scope);
            Assert.Contains(id, Commands.SlateCommandRegistrar.ResolvableIds);
        }

        Assert.Null(Commands.SlateCommandRegistrar.DisabledReason(
            host, Commands.ChordTable.Ids.CanvasShowOutline));
        // §D TD-6: the visual shipped, so its row is as live as the
        // other two — the fact that pinned the DISABLED half now pins
        // the flip.
        Assert.Null(Commands.SlateCommandRegistrar.DisabledReason(
            host, Commands.ChordTable.Ids.CanvasShowVisual));

        // The one that IS shipped switches the shared surface and
        // speaks core's sentence.
        _announced.Clear();
        Commands.SlateCommandRegistrar
            .Resolve(host, Commands.ChordTable.Ids.CanvasShowOutline)!
            .Execute(null);
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        Assert.Equal(CanvasSurfaceKind.Outline, document.Selection.ActiveSurface);
        // Already on the outline, so the switch is a no-op and silent.
        document.AnnouncerForTests.FlushForTests();
        Assert.Empty(_announced);

        document.ShowSurface(CanvasSurfaceKind.Table);
        document.AnnouncerForTests.FlushForTests();
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasSurfaceShown(CanvasSurfaceKind.Table))).Text,
            _announced[^1].Text);

        // And the FLIPPED row drives the same one switch (A15/A18).
        _announced.Clear();
        Commands.SlateCommandRegistrar
            .Resolve(host, Commands.ChordTable.Ids.CanvasShowVisual)!
            .Execute(null);
        Assert.Equal(CanvasSurfaceKind.Visual, document.Selection.ActiveSurface);
        document.AnnouncerForTests.FlushForTests();
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasSurfaceShown(CanvasSurfaceKind.Visual))).Text,
            _announced[^1].Text);
    }

    /// <summary>Every canvas command dies with the vault: the tab and
    /// the surface are gone, so a resolver that still answered would
    /// hand the palette a command over a disposed session.</summary>
    [Fact]
    public void CanvasCommandsAreUnavailableWithNoCanvasTab()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("note0.md");
        var host = new CanvasCommandHost(workspace);
        Assert.Equal(
            Commands.SlateCommandRegistrar.UnavailableReason,
            Commands.SlateCommandRegistrar.DisabledReason(
                host, Commands.ChordTable.Ids.CanvasShowOutline));
    }

    // --- A1/A17: vault-close teardown ----------------------------------------

    /// <summary>
    /// Vault close tears every canvas document down (spec behavior 1):
    /// each holds the shared session and a native handle, and the
    /// session is disposed right after this returns.
    /// </summary>
    [Fact]
    public void DisposingTheWorkspaceShutsDownEveryCanvasDocument()
    {
        var workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        CanvasDocumentViewModel first = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        ((System.Windows.Input.ICommand)workspace.SplitRightCommand).Execute(null);
        workspace.OpenPath("skipped.canvas");
        CanvasDocumentViewModel second = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        Assert.NotSame(first, second);

        workspace.Dispose();

        // A shut-down scheduler refuses every body, so a post-teardown
        // Load cannot reopen a handle over the dying session.
        foreach (CanvasDocumentViewModel document in new[] { first, second })
        {
            CanvasLoadState before = document.State;
            document.Load();
            Assert.Equal(before, document.State);
            Assert.True(document.WhenHandleClosed().IsCompleted);
        }
    }

    /// <summary>The command bridge's host over a live workspace — the
    /// registrar resolves through <c>Workspace</c>, so a null-workspace
    /// stub could not see these rows at all.</summary>
    internal sealed class CanvasCommandHost(WorkspaceViewModel workspace)
        : Commands.ISlateCommandHost
    {
        public WorkspaceViewModel? Workspace => workspace;

        public FilesSidebarViewModel? FileSidebar => null;

        public QuickSwitcherViewModel? QuickSwitcher => null;

        public bool IsVaultOpen => true;

        public System.Windows.Input.ICommand OpenVaultCommand =>
            throw new NotSupportedException();

        public System.Windows.Input.ICommand CloseVaultCommand =>
            throw new NotSupportedException();

        public System.Windows.Input.ICommand ToggleSearchCommand =>
            throw new NotSupportedException();

        public System.Windows.Input.ICommand FindInNoteCommand =>
            throw new NotSupportedException();

        public System.Windows.Input.ICommand OpenSettingsCommand =>
            throw new NotSupportedException();

        public System.Windows.Input.ICommand SwitchThemeCommand =>
            throw new NotSupportedException();
    }

    // --- B2: a disk change the shell made must reach the surface -----------

    /// <summary>
    /// The site named "reload open tab from disk" reloads a canvas from
    /// disk. Attach is a registry HIT for an already-open path and a hit
    /// returns the document exactly as it stands, so the outline used to
    /// keep rendering the PRE-restore rows right after this shell
    /// announced the restore.
    /// </summary>
    /// <remarks>
    /// Driven at the reload site rather than through the whole History
    /// restore: W4-7's restore carries its own preconditions for a
    /// non-markdown tab (the CAS basis is the history head hash), and a
    /// `.canvas` tab does not satisfy them end to end in this harness —
    /// an observation about W4-7's path, recorded rather than worked
    /// around, and orthogonal to whether THIS site reloads.
    /// </remarks>
    [Fact]
    public void RestoringAVersionReloadsAnOpenCanvasTab()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        Assert.Contains(document.Outline, row => row.NodeId == "question");
        document.SelectNode("evidence", announce: false);

        // What a restore does: the bytes on disk change under an open
        // tab, and the shell then routes its reload site.
        File.WriteAllText(
            Path.Combine(_fixture.Root, "board.canvas"),
            """
            {
              "nodes": [
                {"id":"evidence","type":"text","text":"Evidence so far","x":0,"y":0,"width":220,"height":140},
                {"id":"after","type":"text","text":"Restored body","x":0,"y":200,"width":240,"height":140}
              ],
              "edges": []
            }
            """);
        workspace.ReloadOpenTabFromDiskForTests("board.canvas");

        // Same shared document object — and it now agrees with disk.
        Assert.Same(document, workspace.ActiveGroup.ActiveTab!.Canvas);
        Assert.Equal(CanvasLoadState.Ready, document.State);
        Assert.Contains(document.Outline, row => row.NodeId == "after");
        Assert.DoesNotContain(document.Outline, row => row.NodeId == "question");
        // Selection survives where the node did (the reload keeps it).
        Assert.Equal("evidence", document.Selection.Selected);
    }

    /// <summary>The registry hit is what made the stale render
    /// possible, and it is still a hit: the reload must work THROUGH
    /// the shared document, not by replacing it.</summary>
    [Fact]
    public void TheReloadKeepsTheSharedDocumentObject()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel first =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        ((System.Windows.Input.ICommand)workspace.DuplicateTabCommand).Execute(null);
        WorkspaceTabViewModel second =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel shared =
            Assert.IsType<CanvasDocumentViewModel>(first.Canvas);
        Assert.Same(shared, second.Canvas);

        workspace.ReloadOpenTabFromDiskForTests("board.canvas");

        Assert.Same(shared, first.Canvas);
        Assert.Same(shared, second.Canvas);
        Assert.Equal(CanvasLoadState.Ready, shared.State);
    }

    // --- M1: activation routes on the TARGET, not the kind -----------------

    /// <summary>
    /// An image card opens in its default app, never in a Markdown
    /// editor tab. `ItemForPath` calls every extension that is not
    /// `.canvas`/`.base` Markdown, so routing image cards through the
    /// note-open seam replaced the canvas tab with an editor over the
    /// PNG's bytes. The mac reference routes on the target's extension
    /// (`CanvasContainerView.swift:168–187`), and the vocabulary's
    /// `CanvasOpenTarget.DefaultApp` arm exists for exactly this.
    /// </summary>
    [Fact]
    public void ActivatingAnImageCardOpensItInTheDefaultAppNotAnEditorTab()
    {
        File.WriteAllBytes(
            Path.Combine(_fixture.Root, "diagram.png"),
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        File.WriteAllText(
            Path.Combine(_fixture.Root, "media.canvas"),
            """
            {"nodes":[
              {"id":"pic","type":"file","file":"diagram.png","x":0,"y":0,"width":10,"height":10},
              {"id":"doc","type":"file","file":"note0.md","x":0,"y":40,"width":10,"height":10}
            ],"edges":[]}
            """);
        using var cancel = new CancelToken();
        _session.ScanInitial(cancel);

        CanvasDocumentViewModel document = NewDocument("media.canvas");
        document.Load();
        _announced.Clear();
        string? media = null;
        string? navigated = null;
        document.OpenMediaCardFromSurface = target =>
        {
            media = target;
            return true;
        };
        document.OpenFileCardFromSurface = (target, _) =>
        {
            navigated = target;
            return true;
        };

        // The image: the shell's default app, announced as such.
        Assert.Equal(CanvasActivation.Opened, document.Activate(Row(document, "pic")));
        Assert.Equal("diagram.png", media);
        Assert.Null(navigated);
        document.AnnouncerForTests.FlushForTests();
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasOpened(
                    Row(document, "pic").Title, CanvasOpenTarget.DefaultApp))).Text,
            _announced[^1].Text);

        // A Markdown target still opens the note tab.
        media = null;
        Assert.Equal(CanvasActivation.Navigated, document.Activate(Row(document, "doc")));
        Assert.Equal("note0.md", navigated);
        Assert.Null(media);
        document.Shutdown();
    }

    /// <summary>The routing predicate itself — mac's `hasSuffix` test,
    /// including the case-insensitivity that makes `.MD` a note.</summary>
    [Theory]
    [InlineData("note.md", true)]
    [InlineData("NOTE.MD", true)]
    [InlineData("deep/path/note.markdown", true)]
    [InlineData("diagram.png", false)]
    [InlineData("clip.mp4", false)]
    [InlineData("no-extension", false)]
    public void MarkdownTargetsAreTheOnesThatOpenAsNotes(string target, bool expected) =>
        Assert.Equal(expected, CanvasDocumentViewModel.IsMarkdownTarget(target));

    /// <summary>A media target that escapes the vault is refused rather
    /// than handed to the shell: a `.canvas` file is untrusted input and
    /// `../../` in a file node would otherwise open anything on the
    /// disk.</summary>
    [Fact]
    public void AMediaTargetOutsideTheVaultIsNeverHandedToTheShell()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        Func<string, bool> open = Assert.IsType<Func<string, bool>>(
            document.OpenMediaCardFromSurface);

        Assert.False(open("../outside.png"));
        Assert.False(open("../../etc/passwd"));
        Assert.False(open("nowhere.png"));
    }

    /// <summary>
    /// The shell-execution gate (CD-38), through the PRODUCTION closure
    /// the workspace installs — not a stub. A benign in-vault media file
    /// reaches the opener seam with the path it should; a non-media
    /// extension never reaches it at all.
    /// </summary>
    /// <remarks>
    /// `Process.Start(UseShellExecute: true)` is `ShellExecute`, which
    /// EXECUTES what it is handed. A canvas is untrusted input — it
    /// arrives over sync, from a shared vault, from Obsidian — so a
    /// `{"type":"file","file":"setup.exe"}` node would have launched on
    /// one Enter. The stubbed activation facts above cannot see this:
    /// they replace the very closure that carries the gate.
    /// </remarks>
    [Fact]
    public void TheProductionMediaSeamOpensMediaAndRefusesEverythingElse()
    {
        File.WriteAllBytes(
            Path.Combine(_fixture.Root, "diagram.png"),
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        File.WriteAllBytes(
            Path.Combine(_fixture.Root, "setup.exe"), [0x4D, 0x5A, 0x90, 0x00]);
        File.WriteAllText(
            Path.Combine(_fixture.Root, "shell.canvas"),
            """
            {"nodes":[
              {"id":"pic","type":"file","file":"diagram.png","x":0,"y":0,"width":10,"height":10},
              {"id":"exe","type":"file","file":"setup.exe","x":0,"y":40,"width":10,"height":10}
            ],"edges":[]}
            """);

        var launched = new List<string>();
        using var workspace = new WorkspaceViewModel(
            _session,
            _fixture.Root,
            () => [],
            _ => { },
            startInteractionBackgroundWork: false,
            announceRendered: _announced.Add,
            externalOpener: target =>
            {
                launched.Add(target);
                return true;
            });
        workspace.OpenPath("shell.canvas");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        _announced.Clear();

        // Media: the real closure resolves it under the vault root and
        // hands the shell the file BY IDENTITY — the extended \\?\ form
        // that names exactly the in-vault file, compared here on OS
        // identity rather than string, which is the round-3 point.
        Assert.Equal(CanvasActivation.Opened, document.Activate(Row(document, "pic")));
        string handed = Assert.Single(launched);
        Assert.Equal(
            CanvasMediaPolicy.IdentityForTests(
                Path.Combine(_fixture.Root, "diagram.png")),
            CanvasMediaPolicy.IdentityForTests(handed));
        document.AnnouncerForTests.FlushForTests();
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasOpened(
                    Row(document, "pic").Title, CanvasOpenTarget.DefaultApp))).Text,
            _announced[^1].Text);

        // The executable: refused before the closure is consulted, and
        // audibly — never silent, never launched.
        launched.Clear();
        _announced.Clear();
        Assert.Equal(CanvasActivation.Refused, document.Activate(Row(document, "exe")));
        Assert.Empty(launched);
        document.AnnouncerForTests.FlushForTests();
        RenderedAnnouncement refusal = Assert.Single(_announced);
        Assert.Equal(A11yPriority.High, refusal.Priority);
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasBlocked(
                    new CanvasBlockedReason.FileTypeNotOpenable("setup.exe")))).Text,
            refusal.Text);
    }

    /// <summary>
    /// A media file that EXISTS but cannot be opened announces a
    /// REFUSAL, never "missing from the vault" (Codoki round 2).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every failure of the media open below the existence check is a
    /// refusal of a present file: the containment gate rejecting a
    /// junction that escapes the vault, the TOCTOU revalidation catching
    /// a swap, ShellExecute finding no association, or — the arm driven
    /// here — the identity query failing on a volume whose filesystem
    /// does not answer <c>FileIdInfo</c>, which is CD-38's recorded
    /// NTFS/ReFS limitation and therefore a SHIPPING configuration, not a
    /// hypothetical.
    /// </para>
    /// <para>
    /// Announcing <c>CanvasFileNotFound</c> for these rendered "…is
    /// missing from the vault. Use Locate File to repoint this card." —
    /// a false statement AND a recovery that would repoint a card whose
    /// target is fine. On a FAT32/exFAT vault it fired for every media
    /// file in the canvas. Mutation-verified: swapping the arm back to
    /// <c>CanvasFileNotFound</c> fails this fact.
    /// </para>
    /// </remarks>
    [Fact]
    public void AMediaFileThatExistsButCannotBeOpenedRefusesRatherThanClaimingItIsMissing()
    {
        File.WriteAllBytes(
            Path.Combine(_fixture.Root, "present.png"),
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        File.WriteAllText(
            Path.Combine(_fixture.Root, "unopenable.canvas"),
            """
            {"nodes":[
              {"id":"pic","type":"file","file":"present.png","x":0,"y":0,"width":10,"height":10}
            ],"edges":[]}
            """);

        var launched = new List<string>();
        using var workspace = new WorkspaceViewModel(
            _session,
            _fixture.Root,
            () => [],
            _ => { },
            startInteractionBackgroundWork: false,
            announceRendered: _announced.Add,
            externalOpener: target =>
            {
                launched.Add(target);
                return true;
            });
        workspace.OpenPath("unopenable.canvas");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);

        // The premise: the file is genuinely THERE, so a "missing" claim
        // could only ever be false.
        Assert.True(File.Exists(Path.Combine(_fixture.Root, "present.png")));

        _announced.Clear();
        try
        {
            // The volume refuses to answer the identity query — the whole
            // production gate runs, and fails closed.
            CanvasMediaPolicy.FailIdentityQueryForTests = true;
            Assert.Equal(
                CanvasActivation.Refused, document.Activate(Row(document, "pic")));
        }
        finally
        {
            CanvasMediaPolicy.FailIdentityQueryForTests = false;
        }

        Assert.Empty(launched);
        document.AnnouncerForTests.FlushForTests();
        RenderedAnnouncement refusal = Assert.Single(_announced);
        Assert.Equal(A11yPriority.High, refusal.Priority);
        Assert.Equal(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasActionFailed(
                    CanvasFailedAction.CanvasAction, "present.png"))).Text,
            refusal.Text);
        // And explicitly NOT the absence sentence, which is the wrong
        // answer this fact exists to keep out.
        Assert.NotEqual(
            SlateUniffiMethods.A11yRender(new A11yEvent.Canvas(
                new CanvasA11yEvent.CanvasFileNotFound("present.png"))).Text,
            refusal.Text);
    }

    /// <summary>
    /// The gate's set is core's `media_class`, transliterated because it
    /// is not exported — including both of core's edge rules: the
    /// BASENAME's real extension, and a dotfile like `.mov` being a
    /// hidden file rather than a video.
    /// </summary>
    [Theory]
    [InlineData("diagram.png", true)]
    [InlineData("photo.JPEG", true)]
    [InlineData("clip.mp4", true)]
    [InlineData("theme.mov", true)]
    [InlineData("song.flac", true)]
    [InlineData("deep/path/art.webp", true)]
    [InlineData("deep\\path\\art.avif", true)]
    [InlineData("setup.exe", false)]
    [InlineData("run.bat", false)]
    [InlineData("script.ps1", false)]
    [InlineData("payload.lnk", false)]
    [InlineData("archive.zip", false)]
    [InlineData("doc.pdf", false)]
    // Core: "a file with no `.` in its basename (even one literally
    // named `mov`) is not media".
    [InlineData("mov", false)]
    [InlineData("deep.dir/plainfile", false)]
    // Core: a dotfile like `.mov` is hidden, not media.
    [InlineData(".mov", false)]
    [InlineData("deep/.png", false)]
    [InlineData("", false)]
    public void TheMediaGateIsCoresClassification(string target, bool expected) =>
        Assert.Equal(expected, CanvasMediaPolicy.IsOpenableMedia(target));

    /// <summary>
    /// M2's last hole: one document serves every pane on the path, so an
    /// unaddressed focus request landed in all of them. Opening in pane
    /// B must not pull focus out of pane A.
    /// </summary>
    [Fact]
    public void OpeningACanvasInOnePaneNeverLandsFocusInAnother() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel paneA =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        ((System.Windows.Input.ICommand)workspace.SplitRightCommand).Execute(null);
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel paneB =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.NotSame(paneA, paneB);
        // The registry shares ONE document across the two panes — which
        // is what made a broadcast reach both surfaces.
        Assert.Same(paneA.Canvas, paneB.Canvas);

        // Two mounted surfaces, each carrying its own tab as DataContext
        // exactly as the tab template gives it.
        var surfaceA = new CanvasSurfaceView { DataContext = paneA, Model = paneA.Canvas };
        var surfaceB = new CanvasSurfaceView { DataContext = paneB, Model = paneB.Canvas };
        var panel = new StackPanel();
        panel.Children.Add(surfaceA);
        panel.Children.Add(surfaceB);
        using var host = Host(panel);

        // Addressed to pane A — the surface mounted FIRST, and therefore
        // the one a broadcast would lose to. With the guard, only A
        // lands. Without it both land and B, subscribed second, wins the
        // last word: asserting on A is what makes the deleted guard
        // fail this fact rather than pass it.
        paneA.Canvas!.RequestFocusLanding(paneA);
        host.UpdateLayout();

        CanvasOutlineRowViewModel? focused = FocusedRow(host);
        Assert.NotNull(focused);
        Assert.Contains(focused, AllRows(surfaceA.OutlineForTests.RootsForTests));
        Assert.DoesNotContain(focused, AllRows(surfaceB.OutlineForTests.RootsForTests));
    });

    private static IEnumerable<CanvasOutlineRowViewModel> AllRows(
        IEnumerable<CanvasOutlineRowViewModel> rows) =>
        rows.SelectMany(row => new[] { row }.Concat(AllRows(row.Children)));

    // --- M2: focus lands when the user asks, and only then -----------------

    /// <summary>
    /// A retarget replaces the document under a reader who never moved,
    /// and the movement verbs still seat them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Presenter attachment needs a false→true keyboard-focus edge or a
    /// canvas chord, and an external rename produces neither: the tab
    /// survives, the reader's keys never leave the filter field, and
    /// `OnModelChanged` detached the surface from X's navigator without
    /// ever introducing it to Y's. Every palette movement verb afterwards
    /// moved the selection and SPOKE the motion while `FocusRow` reached
    /// nobody — the reader hears "card 2 of 5" and the keys are still in
    /// the filter field. That is CD-40's contract (the reader and the
    /// selection agree) broken by an ordinary rename plus one palette
    /// command.
    /// </para>
    /// <para>
    /// The premise below is the same verb BEFORE the rename, so a failure
    /// here is the replacement and not the verb.
    /// </para>
    /// <para>
    /// TWO arms, because the rebind has two clauses and one of them was
    /// unpinned for a wave. With the keys still in the surface,
    /// `IsKeyboardFocusWithin` alone satisfies the rebind and the
    /// AFFINITY clause does nothing — so the second arm hands the keys to
    /// something else first (a palette, a menu, an overlay: the reader's
    /// pane is the one they were LAST in, not the one they are in), which
    /// is the only arrangement in which `wasTheAttachedPane` is the
    /// clause doing the work. Nothing detaches on focus loss, which is
    /// what makes that answer available at all.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARetargetKeepsThePaneTheReaderIsWorkingIn(
        bool keysHeldElsewhere) => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel before =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        var surface = new CanvasSurfaceView { DataContext = tab, Model = tab.Canvas };
        var palette = new TextBox();
        var root = new StackPanel();
        root.Children.Add(surface);
        root.Children.Add(palette);
        using var host = Host(root);

        // The reader is in the filter field.
        Assert.True(
            surface.FilterFieldForTests.Focus(),
            "premise: surface.FilterField refused keyboard focus, so this arrangement never established.");
        host.UpdateLayout();
        // PREMISE: the verb seats them today, so the attachment exists
        // and this fact is about what the replacement does to it.
        before.Navigator.NextCard();
        host.UpdateLayout();
        Assert.True(
            surface.ProjectionHasFocus,
            "the movement verb did not seat the reader even before the "
            + "rename, so this fact would be about the verb.");
        Assert.True(
            surface.FilterFieldForTests.Focus(),
            "premise: surface.FilterField refused keyboard focus, so this arrangement never established.");
        host.UpdateLayout();

        if (keysHeldElsewhere)
        {
            // Something transient takes the keys — and the retarget lands
            // while it holds them.
            Assert.True(
                palette.Focus(),
                "premise: palette refused keyboard focus, so this arrangement never established.");
            host.UpdateLayout();
            Assert.False(surface.IsKeyboardFocusWithin);
        }

        File.Move(
            Path.Combine(_fixture.Root, "board.canvas"),
            Path.Combine(_fixture.Root, "renamed.canvas"));
        workspace.RetargetPath("board.canvas", "renamed.canvas");
        // What the tab template's binding does; the reader did nothing.
        surface.Model = tab.Canvas;
        host.UpdateLayout();
        CanvasDocumentViewModel after =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        Assert.NotSame(before, after);
        Assert.Equal(CanvasLoadState.Ready, after.State);
        Assert.True(
            keysHeldElsewhere
                ? palette.IsKeyboardFocused
                : surface.FilterFieldForTests.IsKeyboardFocused,
            "the retarget moved the reader, which is a different defect.");

        after.Navigator.NextCard();
        host.UpdateLayout();

        Assert.True(
            surface.ProjectionHasFocus,
            "the verb moved the selection and spoke the motion while the "
            + "keys stayed in the filter field — the reader and the "
            + "selection disagree (CD-40), because the replacement "
            + "document's navigator never met this surface.");
        var seated = Assert.IsType<CanvasOutlineItem>(
            System.Windows.Input.Keyboard.FocusedElement);
        CanvasOutlineRowViewModel row =
            Assert.IsType<CanvasOutlineRowViewModel>(seated.DataContext);
        Assert.Equal(after.Selection.Selected, row.Id);
    });

    /// <summary>
    /// A surface that took the keys BEFORE its model arrived still hosts
    /// the verbs.
    /// </summary>
    /// <remarks>
    /// The other clause of the rebind, and the ordering that earns it.
    /// The focus edge attaches through <c>Model?.Navigator</c>, so a
    /// surface that gains keyboard focus while its `Model` is still null
    /// attaches NOTHING — the null-conditional swallows it. The edge will
    /// not come again, because focus is already inside. So the model
    /// arriving has to ask whether the reader is here, and that is what
    /// `IsKeyboardFocusWithin` answers in `OnModelChanged`. Reachable
    /// during tab construction, where the template applies and the
    /// binding resolves in that order.
    /// </remarks>
    [Fact]
    public void ASurfaceThatTookTheKeysBeforeItsModelStillHostsTheVerbs() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { DataContext = new object() };
        using var host = Host(surface);
        Assert.Null(surface.Model);

        // The keys arrive FIRST. Nothing is attached: there is no
        // navigator to attach to yet.
        Assert.True(
            surface.FilterFieldForTests.Focus(),
            "premise: surface.FilterField refused keyboard focus, so this arrangement never established.");
        host.UpdateLayout();

        surface.Model = document;
        host.UpdateLayout();
        Assert.Equal(CanvasLoadState.Ready, document.State);

        document.Navigator.NextCard();
        host.UpdateLayout();

        Assert.True(
            surface.ProjectionHasFocus,
            "the verb moved the selection and spoke it while the keys sat in "
            + "a filter field the navigator had never been told about — the "
            + "focus edge that would have told it happened before there was "
            + "a navigator to tell.");
        document.Shutdown();
    });

    /// <summary>
    /// A retarget publishes without anyone asking, and must not pull
    /// focus out of whatever the user was doing — the invariant the
    /// old code's own comment stated and broke, because focus was a
    /// side effect of the first publish while visible.
    /// </summary>
    [Fact]
    public void ARetargetPublishNeverStealsFocus() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        // DataContext is the tab, as the tab template gives it — this
        // fact does not raise a request, but a surface that cannot tell
        // whose it is is not the production shape.
        var surface = new CanvasSurfaceView { DataContext = tab, Model = tab.Canvas };
        var elsewhere = new TextBox();
        var panel = new StackPanel();
        panel.Children.Add(elsewhere);
        panel.Children.Add(surface);
        using var host = Host(panel);
        Assert.True(
            elsewhere.Focus(),
            "premise: elsewhere refused keyboard focus, so this arrangement never established.");
        Assert.Same(elsewhere, host.FocusedElement());

        File.Move(
            Path.Combine(_fixture.Root, "board.canvas"),
            Path.Combine(_fixture.Root, "renamed.canvas"));
        workspace.RetargetPath("board.canvas", "renamed.canvas");
        surface.DataContext = tab;
        surface.Model = tab.Canvas;
        host.UpdateLayout();

        // A fresh document published rows; focus stayed where the user
        // put it.
        Assert.Equal(CanvasLoadState.Ready, tab.Canvas!.State);
        Assert.NotEmpty(tab.Canvas.Outline);
        Assert.Same(elsewhere, host.FocusedElement());
    });

    /// <summary>
    /// The inverse hole: a second tab on an ALREADY-open path is a
    /// registry hit, so no publish will ever come — and focus landing
    /// keyed on "first publish" never happened for it. It is keyed on
    /// the workspace's user-initiated open funnel instead.
    /// </summary>
    [Fact]
    public void ASecondTabOnAnOpenPathStillLandsFocus() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel first =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        // DataContext is the tab, exactly as the tab template gives it —
        // the focus request is ADDRESSED, so a view that does not know
        // which tab it belongs to is not the production shape.
        var surface = new CanvasSurfaceView { DataContext = first, Model = first.Canvas };
        using var host = Host(surface);

        // The document is already loaded and published; the surface
        // mounts onto a registry HIT — no publish will ever come for it,
        // which is what the old publish-triggered design missed
        // entirely. The request is durable state, so mounting delivers
        // the one OpenPath already raised.
        Assert.Equal(CanvasLoadState.Ready, first.Canvas!.State);
        Assert.Null(first.Canvas.FocusRequest);
        CanvasOutlineRowViewModel landed = Assert.IsType<CanvasOutlineRowViewModel>(
            FocusedRow(host));
        Assert.Equal(first.Canvas.Outline[0].NodeId, landed.Id);

        // And a fresh request on the same already-open document still
        // lands, with no publish anywhere in sight.
        first.Canvas.SelectNode("loose", announce: false);
        workspace.RequestActiveEditorFocus();
        host.UpdateLayout();
        Assert.Null(first.Canvas.FocusRequest);
        Assert.NotNull(FocusedRow(host));
    });

    /// <summary>An empty canvas has no row to land on; focus goes to the
    /// onboarding region rather than nowhere (m4).</summary>
    [Fact]
    public void AnEmptyCanvasLandsFocusOnTheOnboardingRegion() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("blank.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        Assert.Empty(document.Outline);
        var surface = new CanvasSurfaceView { DataContext = tab, Model = document };
        using var host = Host(surface);

        // The production route: the workspace's open funnel, addressed.
        workspace.RequestActiveEditorFocus();
        host.UpdateLayout();
        Assert.Same(surface.OnboardingForTests, host.FocusedElement());
    });

    /// <summary>t0 §3: a failure a keyboard user cannot reach is a
    /// failure nobody reported (m7).</summary>
    [Fact]
    public void TheFailureBannerIsAFocusableRegion() => RunSta(() =>
    {
        CanvasDocumentViewModel broken = NewDocument("broken.canvas");
        broken.Load();
        var surface = new CanvasSurfaceView { Model = broken };
        Assert.True(surface.StateBannerForTests.Focusable);
        Assert.True(System.Windows.Input.KeyboardNavigation.GetIsTabStop(
            surface.StateBannerForTests));

        CanvasDocumentViewModel ready = NewDocument("board.canvas");
        ready.Load();
        surface.Model = ready;
        // A transient "Opening canvas…" is not a tab stop that vanishes
        // under the cursor.
        Assert.False(surface.StateBannerForTests.Focusable);
        broken.Shutdown();
        ready.Shutdown();
    });

    /// <summary>
    /// A failure does not erase the durable selection intent: the
    /// failed load clears the SEAT — there are no rows — but the next
    /// successful load's rebase resolves the intent and the selection
    /// comes back (task T3; the design's "a node that comes back on the
    /// next load should come back selected").
    /// </summary>
    [Fact]
    public void AFailedLoadKeepsTheSelectionIntentForTheNextOne()
    {
        string board = Path.Combine(_fixture.Root, "board.canvas");
        string moved = Path.Combine(_fixture.Root, "board.canvas.away");
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        document.SelectNode("evidence", announce: false);
        Assert.Equal("evidence", document.Selection.Selected);

        File.Move(board, moved);
        try
        {
            document.Load();
            Assert.Equal(CanvasLoadState.Failed, document.State);
            Assert.Null(document.Selection.Selected);
        }
        finally
        {
            File.Move(moved, board);
        }

        document.Load();
        Assert.Equal(CanvasLoadState.Ready, document.State);
        Assert.Equal("evidence", document.Selection.Selected);
        document.Shutdown();
    }

    /// <summary>
    /// The clear APPLIES its widen (task T6, after its review): with the
    /// keystroke's publication left unapplied, the next needle's
    /// in-flight window showed the cleared filter's rows and count — a
    /// retired needle's answer under the new one.
    /// </summary>
    [Fact]
    public void TheClearAppliesItsWidenSoTheNextKeystrokeCannotResurrectOldRows()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        document.FilterText = "question";
        Assert.Equal(CanvasAnswerState.Answered, document.AppliedFilterAnswerForTests);
        _ = Assert.Single(document.FilteredOutline);

        document.FilterText = " ";

        Assert.Equal(CanvasAnswerState.Unfiltered, document.AppliedFilterAnswerForTests);
        Assert.False(document.Filter.Narrowed, "the widen is applied, not just published.");
        Assert.Equal(document.Outline.Count, document.FilteredOutline.Count);

        document.FilterText = "evidence";
        Assert.Equal(CanvasAnswerState.Answered, document.AppliedFilterAnswerForTests);
        _ = Assert.Single(document.FilteredOutline);
        document.Shutdown();
    }

    /// <summary>
    /// SEAM 3's ordering, pinned at the source: the retired publication
    /// precedes the base shutdown in <c>Shutdown</c>, so a load issued
    /// between the two is refused by the model rather than silently
    /// dropped by the scheduler (task T3). Reversing the writes returns
    /// the silent drop — a request published onto a document whose
    /// worker will never run — and the window between two adjacent
    /// writes is not one a barrier can be put into, so the order is
    /// asserted where it lives, the way the render predicate is.
    /// </summary>
    [Fact]
    public void TheRetiredPublicationPrecedesTheBaseShutdown()
    {
        string source = File.ReadAllText(Path.Combine(
            SourceText.RepoRoot(), "apps", "slate-windows", "src", "SlateWindows",
            "Canvas", "CanvasDocumentViewModel.cs"));
        int shutdown = source.IndexOf(
            "internal override void Shutdown()", StringComparison.Ordinal);
        Assert.True(shutdown >= 0, "premise: the teardown method moved.");
        int retired = source.IndexOf(
            "_slot.Publish(s => s.WithRetired())", shutdown, StringComparison.Ordinal);
        int baseShutdown = source.IndexOf("base.Shutdown();", shutdown, StringComparison.Ordinal);
        Assert.True(retired >= 0 && baseShutdown >= 0, "premise: a write moved out of the teardown.");
        Assert.True(
            retired < baseShutdown,
            "the base shutdown precedes the retired publication: a load issued in "
            + "between is accepted by the model and dropped by the scheduler — the "
            + "silent drop SEAM 3 exists to make impossible.");
    }

    // --- M3: the production scheduling mode's own interleavings -------------

    /// <summary>
    /// The W4-5 lesson, applied to teardown: a shutdown landing while a
    /// load body is in flight must publish nothing and still close the
    /// handle exactly once. Synchronous mode orders the body before the
    /// shutdown can interleave at all, so this fact only exists in the
    /// production mode.
    /// </summary>
    /// <remarks>
    /// The body is PARKED behind a work gate until the shutdown has
    /// landed, so "in flight" is arranged rather than hoped for. Called
    /// back to back, Load and Shutdown left the body free to run first:
    /// a test thread descheduled between them watched the whole load
    /// publish before the teardown began (CI, 2026-09-22, the retarget
    /// fact below). The interleavings INSIDE a running delivery are the
    /// pipeline's barrier facts (ADeliveryRacingTeardownIsSafeInBothOrders).
    /// </remarks>
    [Fact]
    public async Task AShutdownDuringAnInFlightLoadNeverPublishesAndClosesTheHandle()
    {
        CanvasDocumentViewModel document = NewAsyncDocument("board.canvas");
        int published = 0;
        document.OutlinePublished += (_, _) => published++;
        var parked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        document.GateWorkOn(parked.Task);

        document.Load();
        document.Shutdown();
        parked.SetResult();
        await QuiesceAsync(document);
        await document.WhenHandleClosed();

        // The parked body is refused when the gate opens (the scheduler's
        // post-wait check); what must never happen is a Ready surface
        // after teardown.
        Assert.NotEqual(CanvasLoadState.Ready, document.State);
        Assert.Equal(0, published);
        Assert.Empty(document.Outline);
        // Refused afterwards, forever.
        document.Load();
        await QuiesceAsync(document);
        Assert.NotEqual(CanvasLoadState.Ready, document.State);
    }

    /// <summary>
    /// Two loads in flight: the generation guard drops the first body's
    /// publish, so the surface is published exactly once and from the
    /// LATER open. Without the guard both would publish and the second's
    /// rows could be overwritten by the first's.
    /// </summary>
    [Fact]
    public async Task ASecondLoadSupersedesTheFirstPublish()
    {
        CanvasDocumentViewModel document = NewAsyncDocument("board.canvas");
        int published = 0;
        document.OutlinePublished += (_, _) => published++;

        document.Load();
        document.Load();
        await QuiesceAsync(document);

        Assert.Equal(CanvasLoadState.Ready, document.State);
        Assert.Equal(1, published);
        Assert.NotEmpty(document.Outline);
        document.Shutdown();
        await document.WhenHandleClosed();
    }

    /// <summary>
    /// A retarget while the old document is still loading: the old one
    /// is shut down mid-flight and the new one at the new path is the
    /// only thing that publishes.
    /// </summary>
    [Fact]
    public async Task ARetargetDuringAnInFlightLoadPublishesOnlyTheNewDocument()
    {
        CanvasDocumentViewModel stale = NewAsyncDocument("board.canvas");
        int stalePublished = 0;
        stale.OutlinePublished += (_, _) => stalePublished++;
        // Parked until the retarget's shutdown has landed (see the
        // teardown fact above): unparked, a descheduled test thread let
        // this load publish first, and CI failed on it.
        var parked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stale.GateWorkOn(parked.Task);
        stale.Load();
        stale.Shutdown();
        parked.SetResult();

        CanvasDocumentViewModel fresh = NewAsyncDocument("skipped.canvas");
        int freshPublished = 0;
        fresh.OutlinePublished += (_, _) => freshPublished++;
        fresh.Load();

        await QuiesceAsync(stale);
        await QuiesceAsync(fresh);
        await stale.WhenHandleClosed();

        Assert.Equal(0, stalePublished);
        Assert.NotEqual(CanvasLoadState.Ready, stale.State);
        Assert.Equal(1, freshPublished);
        Assert.Equal(CanvasLoadState.Ready, fresh.State);
        fresh.Shutdown();
        await fresh.WhenHandleClosed();
    }

    /// <summary>Production scheduling, a NULL SynchronizationContext so
    /// publishes run inline on the worker: after a drain every publish
    /// has been applied (with xunit's context they would still be
    /// queued) — the history async-suite pattern.</summary>
    private CanvasDocumentViewModel NewAsyncDocument(string path)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return new CanvasDocumentViewModel(
                _session,
                path,
                new CanvasAnnouncer(_announced.Add, TimeSpan.FromMinutes(1)),
                synchronousForTests: false);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    /// <summary>Drain repeatedly: a drained body can have queued
    /// follow-up work the drain's snapshot missed.</summary>
    private static async Task QuiesceAsync(CanvasDocumentViewModel document)
    {
        for (int round = 0; round < 20; round++)
        {
            await document.DrainForTests();
            await Task.Delay(2);
        }
    }

    // --- B3: a rename lands new bytes at the DESTINATION -------------------

    /// <summary>
    /// The atomic-save shape: write a temp file, rename it onto the open
    /// canvas. The SOURCE was never open, so the registry re-key loop
    /// does nothing — and the destination document went on rendering the
    /// pre-rename rows.
    /// </summary>
    [Fact]
    public void ARenameOntoAnOpenCanvasReloadsTheDestination()
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        Assert.Contains(document.Outline, row => row.NodeId == "question");

        File.WriteAllText(
            Path.Combine(_fixture.Root, "board.canvas.tmp"),
            """
            {"nodes":[
              {"id":"after","type":"text","text":"Renamed in","x":0,"y":0,"width":10,"height":10}
            ],"edges":[]}
            """);
        File.Move(
            Path.Combine(_fixture.Root, "board.canvas.tmp"),
            Path.Combine(_fixture.Root, "board.canvas"),
            overwrite: true);
        workspace.RetargetPath("board.canvas.tmp", "board.canvas");

        Assert.Same(document, workspace.ActiveGroup.ActiveTab!.Canvas);
        Assert.Equal(CanvasLoadState.Ready, document.State);
        Assert.Contains(document.Outline, row => row.NodeId == "after");
        Assert.DoesNotContain(document.Outline, row => row.NodeId == "question");
    }

    /// <summary>
    /// Both open: the destination reloads and the source's tabs retarget
    /// onto it, so the two panes end up on ONE document showing the
    /// bytes that are actually on disk.
    /// </summary>
    [Fact]
    public void ARenameWithBothPathsOpenReloadsTheDestinationAndRetargetsTheSource()
    {
        File.WriteAllText(
            Path.Combine(_fixture.Root, "source.canvas"),
            """
            {"nodes":[{"id":"src","type":"text","text":"Source","x":0,"y":0,"width":10,"height":10}],"edges":[]}
            """);
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel destinationTab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel destination = Assert.IsType<CanvasDocumentViewModel>(
            destinationTab.Canvas);
        ((System.Windows.Input.ICommand)workspace.SplitRightCommand).Execute(null);
        workspace.OpenPath("source.canvas");
        WorkspaceTabViewModel sourceTab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        Assert.NotSame(destination, sourceTab.Canvas);

        File.Move(
            Path.Combine(_fixture.Root, "source.canvas"),
            Path.Combine(_fixture.Root, "board.canvas"),
            overwrite: true);
        workspace.RetargetPath("source.canvas", "board.canvas");

        // One document for the one path, and it agrees with disk.
        CanvasDocumentViewModel survivor = Assert.IsType<CanvasDocumentViewModel>(
            destinationTab.Canvas);
        Assert.Same(survivor, sourceTab.Canvas);
        Assert.Equal(CanvasLoadState.Ready, survivor.State);
        Assert.Contains(survivor.Outline, row => row.NodeId == "src");
        Assert.DoesNotContain(survivor.Outline, row => row.NodeId == "question");
    }

    // --- E14: the file card's anchor lands the caret, through the workspace ---

    /// <summary>§H TH-11 (E14, IH-47): a file card whose subpath is a
    /// heading anchor, activated over the WORKSPACE's own seam, opens the
    /// note in the current tab and — after the asynchronous resolution is
    /// pumped — parks the caret EXACTLY at the heading's line and speaks
    /// the editor's own ScrolledToHeading; the canvas announcer says
    /// nothing, because a hit is the editor's sentence (HD-6).</summary>
    [Fact]
    public void AFileCardHeadingAnchorLandsTheCaretAtTheHeadingThroughTheWorkspace()
    {
        var shell = new List<A11yEvent>();
        using WorkspaceViewModel workspace = NewWorkspace(shell.Add);
        workspace.OpenPath("anchors.canvas");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        Assert.Equal(CanvasLoadState.Ready, document.State);
        _announced.Clear();

        Assert.Equal(CanvasActivation.Navigated, document.Activate(Row(document, "head")));
        WorkspaceTabViewModel tab = Assert.IsType<WorkspaceTabViewModel>(
            workspace.ActiveGroup.ActiveTab);
        Assert.Equal("note0.md", tab.Path);
        PumpUntil(() => tab.AnchorNavigationPublishCountForTests == 1);

        Assert.Equal(tab.Text.IndexOf("# Note 0", StringComparison.Ordinal), tab.EditorCaretOffset);
        // The shell also speaks the tab open itself; the anchor's sentence
        // is the editor's, once, and no miss rides beside it.
        Assert.Equal("Note 0", Assert.Single(shell.OfType<A11yEvent.ScrolledToHeading>()).Heading);
        Assert.DoesNotContain(shell, e => e is A11yEvent.HeadingNotFound);
        document.AnnouncerForTests.FlushForTests();
        Assert.Empty(_announced);
    }

    /// <summary>§H TH-11 (E14, IH-47): the block twin — a
    /// <c>#^id</c> subpath is a block anchor (A13), the caret lands
    /// exactly at the block's line and the editor speaks its own
    /// "Scrolled to block" sentence.</summary>
    [Fact]
    public void AFileCardBlockAnchorLandsTheCaretAtTheBlockThroughTheWorkspace()
    {
        var shell = new List<A11yEvent>();
        using WorkspaceViewModel workspace = NewWorkspace(shell.Add);
        workspace.OpenPath("anchors.canvas");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        Assert.Equal(new LinkAnchor("block", "ref1"), document.AnchorFor("blk"));
        _announced.Clear();

        Assert.Equal(CanvasActivation.Navigated, document.Activate(Row(document, "blk")));
        WorkspaceTabViewModel tab = Assert.IsType<WorkspaceTabViewModel>(
            workspace.ActiveGroup.ActiveTab);
        Assert.Equal("blocknote.md", tab.Path);
        PumpUntil(() => tab.AnchorNavigationPublishCountForTests == 1);

        Assert.Equal(
            tab.Text.IndexOf("The referenced paragraph", StringComparison.Ordinal),
            tab.EditorCaretOffset);
        Assert.Equal(
            "Scrolled to block ref1.",
            Assert.Single(shell.OfType<A11yEvent.HostComposed>()).Text);
        Assert.DoesNotContain(shell, e => e is A11yEvent.HeadingNotFound);
        document.AnnouncerForTests.FlushForTests();
        Assert.Empty(_announced);
    }

    /// <summary>§H TH-11 (E14, IH-47; TH-6's consumer at the workspace
    /// level): a heading the note does not have opens the note, leaves the
    /// caret where it was, and is spoken ONCE as the canvas reason with
    /// the heading and the file — through the shell, because the canvas
    /// document is already retired once the note replaced it in the
    /// current tab (the defect this fact found in TH-6's route); the
    /// editor's generic miss never reaches the shell.</summary>
    [Fact]
    public void AFileCardAnchorMissThroughTheWorkspaceSpeaksTheCanvasReasonOnce()
    {
        var shell = new List<A11yEvent>();
        using WorkspaceViewModel workspace = NewWorkspace(shell.Add);
        workspace.OpenPath("anchors.canvas");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        _announced.Clear();

        Assert.Equal(CanvasActivation.Navigated, document.Activate(Row(document, "miss")));
        WorkspaceTabViewModel tab = Assert.IsType<WorkspaceTabViewModel>(
            workspace.ActiveGroup.ActiveTab);
        Assert.Equal("note0.md", tab.Path);
        int caretBefore = tab.EditorCaretOffset;
        PumpUntil(() => tab.AnchorNavigationPublishCountForTests == 1);

        Assert.Equal(caretBefore, tab.EditorCaretOffset);
        Assert.DoesNotContain(shell, e => e is A11yEvent.HeadingNotFound or A11yEvent.ScrolledToHeading);
        Assert.DoesNotContain(shell, e => e is A11yEvent.HostComposed h && h.Text.Contains("not found", StringComparison.Ordinal));
        // The document is RETIRED by now — the note replaced it in the
        // current tab — so the reason cannot come through its announcer.
        Assert.True(document.AnnouncerForTests.IsRetired);
        Assert.Equal(
            new CanvasA11yEvent.CanvasBlocked(
                new CanvasBlockedReason.HeadingNotFound("Nowhere", "note0.md")),
            Assert.IsType<A11yEvent.Canvas>(Assert.Single(shell.OfType<A11yEvent.Canvas>())).Event);
        Assert.Empty(_announced);
    }

    // --- B4: the gate is physical and fails closed -------------------------

    /// <summary>
    /// Containment is checked against the target's PHYSICAL identity. A
    /// symlink inside the vault whose terminal target is outside it has
    /// a path that starts with the vault root, so a textual prefix check
    /// admits it and the shell opens a file the vault never contained.
    /// </summary>
    [Fact]
    public void AnInVaultSymlinkPointingOutsideTheVaultIsRefused()
    {
        string outside = Path.Combine(Path.GetTempPath(), $"slate-outside-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outside);
        try
        {
            string realFile = Path.Combine(outside, "elsewhere.png");
            File.WriteAllBytes(realFile, [0x89, 0x50, 0x4E, 0x47]);
            string link = Path.Combine(_fixture.Root, "innocent.png");
            try
            {
                File.CreateSymbolicLink(link, realFile);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                // Symlink creation needs Developer Mode or elevation.
                // Skipping silently would make this fact meaningless, so
                // it says so — and the fail-closed fact below covers the
                // policy's other half unconditionally.
                Assert.Fail(
                    "this box cannot create symlinks, so the physical-containment "
                    + "arm of CD-38 went unchecked: enable Developer Mode or run "
                    + $"elevated. ({exception.GetType().Name})");
                return;
            }

            // A plain in-vault media file still opens...
            File.WriteAllBytes(
                Path.Combine(_fixture.Root, "real.png"), [0x89, 0x50, 0x4E, 0x47]);
            Assert.NotNull(
                CanvasMediaPolicy.ResolveInsideVault(_fixture.Root, "real.png"));
            // ...and the link out of the vault does not.
            Assert.Null(
                CanvasMediaPolicy.ResolveInsideVault(_fixture.Root, "innocent.png"));
        }
        finally
        {
            try
            {
                Directory.Delete(outside, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>
    /// Fail CLOSED: every malformed target the framework throws on is a
    /// refusal, never an exception escaping into the activation and
    /// never a launch. An escaping exception would abort the activation
    /// without saying anything, which is the one outcome t0 forbids.
    /// </summary>
    [Theory]
    [InlineData("has\0nul.png")]
    [InlineData("CON.png")]
    [InlineData("   ")]
    [InlineData("..")]
    [InlineData("C:\\Windows\\System32\\calc.png")]
    [InlineData("\\\\server\\share\\thing.png")]
    public void AMalformedMediaTargetIsRefusedRatherThanThrown(string target)
    {
        string? resolved = CanvasMediaPolicy.ResolveInsideVault(_fixture.Root, target);
        Assert.Null(resolved);
    }

    /// <summary>And the refusal is AUDIBLE at the activation, not a
    /// silent false: t0's never-silent rule.</summary>
    [Fact]
    public void AMalformedMediaTargetRefusesAudibly()
    {
        File.WriteAllText(
            Path.Combine(_fixture.Root, "hostile-media.canvas"),
            "{\"nodes\":[{\"id\":\"bad\",\"type\":\"file\","
            + "\"file\":\"..\\\\..\\\\outside.png\","
            + "\"x\":0,\"y\":0,\"width\":10,\"height\":10}],\"edges\":[]}");
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("hostile-media.canvas");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        _announced.Clear();

        Assert.Equal(CanvasActivation.Refused, document.Activate(Row(document, "bad")));
        document.AnnouncerForTests.FlushForTests();
        Assert.NotEmpty(_announced);
        Assert.Equal(A11yPriority.High, _announced[^1].Priority);
    }

    /// <summary>
    /// The bypass leaf-only resolution left open: a DIRECTORY junction
    /// inside the vault pointing outside it, holding an ordinary
    /// <c>.png</c>. The leaf is not a link, so <c>ResolveLinkTarget</c>
    /// answers null for it and the lexical path still begins with the
    /// vault root — the file opens.
    /// </summary>
    /// <remarks>
    /// Junctions need neither elevation nor Developer Mode, which is why
    /// the symlink fact's "this box may not be able to" caveat does not
    /// apply here and this one has no escape hatch. Mutation-verified
    /// against the ancestor walk.
    /// </remarks>
    [Fact]
    public void AJunctionInsideTheVaultPointingOutsideIsRefused()
    {
        string outside = Path.Combine(
            Path.GetTempPath(), $"slate-junction-outside-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outside);
        try
        {
            // An ordinary media file, outside the vault.
            File.WriteAllBytes(
                Path.Combine(outside, "leaf.png"), [0x89, 0x50, 0x4E, 0x47]);

            // A junction inside the vault pointing at it. No elevation,
            // no Developer Mode — this is the whole point.
            string junction = Path.Combine(_fixture.Root, "assets");
            RunCommand($"mklink /J \"{junction}\" \"{outside}\"");
            Assert.True(
                Directory.Exists(junction) && File.Exists(Path.Combine(junction, "leaf.png")),
                "the junction was not created, so the bypass went unchecked");

            // In-vault by every lexical measure; outside it physically.
            Assert.Null(
                CanvasMediaPolicy.ResolveInsideVault(_fixture.Root, "assets/leaf.png"));

            // ...while a real in-vault file under a real directory still
            // opens, so the check is containment and not a blanket no.
            string real = Path.Combine(_fixture.Root, "media");
            Directory.CreateDirectory(real);
            File.WriteAllBytes(Path.Combine(real, "ok.png"), [0x89, 0x50, 0x4E, 0x47]);
            Assert.NotNull(
                CanvasMediaPolicy.ResolveInsideVault(_fixture.Root, "media/ok.png"));
        }
        finally
        {
            try
            {
                // Remove the junction itself, never its target's contents.
                string junction = Path.Combine(_fixture.Root, "assets");
                if (Directory.Exists(junction))
                {
                    Directory.Delete(junction);
                }
                Directory.Delete(outside, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>A nested junction — the target of a junction itself
    /// under another — still resolves, because the walk substitutes the
    /// deepest linked ancestor and starts again.</summary>
    [Fact]
    public void ANestedJunctionChainStillResolvesOutsideTheVault()
    {
        string outside = Path.Combine(
            Path.GetTempPath(), $"slate-junction-nested-{Guid.NewGuid():N}");
        string inner = Path.Combine(outside, "inner");
        Directory.CreateDirectory(inner);
        try
        {
            File.WriteAllBytes(
                Path.Combine(inner, "leaf.png"), [0x89, 0x50, 0x4E, 0x47]);
            string hop = Path.Combine(_fixture.Root, "hop");
            RunCommand($"mklink /J \"{hop}\" \"{outside}\"");
            Assert.True(Directory.Exists(hop), "the junction was not created");

            Assert.Null(
                CanvasMediaPolicy.ResolveInsideVault(_fixture.Root, "hop/inner/leaf.png"));
        }
        finally
        {
            try
            {
                string hop = Path.Combine(_fixture.Root, "hop");
                if (Directory.Exists(hop))
                {
                    Directory.Delete(hop);
                }
                Directory.Delete(outside, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static void RunCommand(string command)
    {
        using var process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c {command}")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            });
        Assert.NotNull(process);
        Assert.True(process!.WaitForExit(15_000), $"`{command}` did not finish");
    }

    /// <summary>
    /// B1 — the revalidation catches a namespace swap in the TOCTOU
    /// window. The gate resolves the target, then an attacker (the test
    /// seam, standing in for a hostile in-vault sync peer) swaps the
    /// checked directory for an outward junction; the immediate
    /// re-resolution before launch sees the change and refuses.
    /// </summary>
    /// <remarks>
    /// Mutation-verified: removing the revalidation launches the swapped
    /// target. This does not close the residual — the sub-instruction
    /// gap between the final check and ShellExecute's own resolution is
    /// irreducible with a path-taking launcher (CD-38) — it shrinks the
    /// window to near-zero and proves the shrink.
    /// </remarks>
    [Fact]
    public void ASwapInTheTocTouWindowIsCaughtByRevalidation()
    {
        string outside = Path.Combine(
            Path.GetTempPath(), $"slate-toctou-outside-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "evil.png"), [0x89, 0x50, 0x4E, 0x47]);
        string safe = Path.Combine(_fixture.Root, "safe");
        Directory.CreateDirectory(safe);
        File.WriteAllBytes(Path.Combine(safe, "ok.png"), [0x89, 0x50, 0x4E, 0x47]);
        // The click names a plain in-vault directory: `real/ok.png`.
        string real = Path.Combine(_fixture.Root, "real");
        Directory.CreateDirectory(real);
        File.WriteAllBytes(Path.Combine(real, "ok.png"), [0x89, 0x50, 0x4E, 0x47]);

        var launched = new List<string>();
        try
        {
            // In the window, swap `real` (a real directory, checked and
            // valid) for a junction pointing outside the vault.
            CanvasMediaPolicy.BetweenCheckAndLaunchForTests = () =>
            {
                Directory.Delete(real, recursive: true);
                RunCommand($"mklink /J \"{real}\" \"{outside}\"");
            };
            bool opened = CanvasMediaPolicy.OpenMediaInVault(
                _fixture.Root, "real/ok.png", target =>
                {
                    launched.Add(target);
                    return true;
                });

            Assert.False(opened, "the swapped target was launched");
            Assert.Empty(launched);
        }
        finally
        {
            CanvasMediaPolicy.BetweenCheckAndLaunchForTests = null;
            try
            {
                if (Directory.Exists(real)
                    && new DirectoryInfo(real).LinkTarget is not null)
                {
                    Directory.Delete(real);
                }
                Directory.Delete(outside, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>
    /// And without a swap, the gate launches the FULLY-RESOLVED terminal
    /// path — not the vault-relative one the click named — so
    /// ShellExecute's own re-resolution has no reparse point left to
    /// redirect.
    /// </summary>
    [Fact]
    public void TheLaunchedPathIsTheFullyResolvedTerminalIdentity()
    {
        string real = Path.Combine(_fixture.Root, "pics");
        Directory.CreateDirectory(real);
        File.WriteAllBytes(Path.Combine(real, "photo.png"), [0x89, 0x50, 0x4E, 0x47]);

        string? handed = null;
        bool opened = CanvasMediaPolicy.OpenMediaInVault(
            _fixture.Root, "pics/photo.png", target =>
            {
                handed = target;
                return true;
            });

        Assert.True(opened);
        Assert.NotNull(handed);
        // A fully-qualified path, and one that actually points at the
        // file (GetFinalPathNameByHandle, prefix stripped).
        Assert.True(Path.IsPathFullyQualified(handed!));
        Assert.True(File.Exists(handed));
        Assert.EndsWith("photo.png", handed, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The identity primitive itself: two spellings that reach the SAME
    /// file object compare EQUAL, and two different objects compare
    /// UNEQUAL. This is the substrate every containment and revalidation
    /// decision now stands on, so it is pinned directly — the OS-identity
    /// checks that follow are only as good as this.
    /// </summary>
    [Fact]
    public void FileIdentityIsStableAcrossSpellingsAndDistinctAcrossObjects()
    {
        string dir = Path.Combine(_fixture.Root, "id");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "a.png"), [0x89]);
        File.WriteAllBytes(Path.Combine(dir, "b.png"), [0x89]);

        CanvasMediaPolicy.FileIdentity? a1 =
            CanvasMediaPolicy.IdentityForTests(Path.Combine(dir, "a.png"));
        // A different spelling of the SAME file: mixed case (Windows is
        // case-insensitive by default) and a redundant `.\` segment.
        CanvasMediaPolicy.FileIdentity? a2 =
            CanvasMediaPolicy.IdentityForTests(Path.Combine(dir, ".", "A.PNG"));
        CanvasMediaPolicy.FileIdentity? b =
            CanvasMediaPolicy.IdentityForTests(Path.Combine(dir, "b.png"));
        CanvasMediaPolicy.FileIdentity? parent =
            CanvasMediaPolicy.IdentityForTests(dir);

        Assert.NotNull(a1);
        Assert.Equal(a1, a2);          // same object, different spelling
        Assert.NotEqual(a1, b);        // sibling file
        Assert.NotEqual(a1, parent);   // a file is never its directory
        // A path that does not exist has no identity.
        Assert.Null(CanvasMediaPolicy.IdentityForTests(Path.Combine(dir, "gone.png")));
    }

    /// <summary>
    /// Round 4 #2 — the identity primitive is the 128-bit
    /// <c>FILE_ID_INFO</c> (volume serial + 128-bit file id), NOT the
    /// 64-bit <c>nFileIndex</c>, which is documented as NON-UNIQUE on ReFS
    /// and would let two different files compare equal — a fail-OPEN in
    /// the containment gate. This pins that the ReFS-safe class is the one
    /// actually taken on a live handle here.
    /// </summary>
    /// <remarks>
    /// A ReFS volume cannot be created unprivileged, so the ReFS collision
    /// itself is recorded as manual in CD-38. What is pinned is the
    /// PRIMITIVE: <c>GetFileInformationByHandleEx(FileIdInfo=18)</c> with
    /// the 24-byte <c>FILE_ID_INFO</c> layout succeeds on this box (so the
    /// class value, the struct size and the P/Invoke are all correct and
    /// the 64-bit fallback is NOT what runs), and the 128-bit id it
    /// returns distinguishes two genuinely different files. Mutation:
    /// pointing the primitive at the 64-bit path (or a wrong class value)
    /// makes <c>UsesFileIdInfoForTests</c> return false and trips this.
    /// </remarks>
    [Fact]
    public void IdentityIsThe128BitFileIdInfoNotThe64BitIndex()
    {
        string dir = Path.Combine(_fixture.Root, "id128");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "a.png"), [0x89]);
        File.WriteAllBytes(Path.Combine(dir, "b.png"), [0x89]);

        // The 128-bit class is available and succeeds on a real handle
        // here. Since round 5 there is no other identity method, so this
        // failing would mean the gate refuses ALL media on this box —
        // which is the safe direction, but still a defect worth catching.
        Assert.True(
            CanvasMediaPolicy.UsesFileIdInfoForTests(Path.Combine(dir, "a.png")),
            "the 128-bit FILE_ID_INFO primitive did not run — with no fallback "
            + "by design, the gate would now refuse every media file on this host.");

        // And the 128-bit identity distinguishes two different objects.
        CanvasMediaPolicy.FileIdentity? a =
            CanvasMediaPolicy.IdentityForTests(Path.Combine(dir, "a.png"));
        CanvasMediaPolicy.FileIdentity? b =
            CanvasMediaPolicy.IdentityForTests(Path.Combine(dir, "b.png"));
        Assert.NotNull(a);
        Assert.NotEqual(a, b);
    }

    /// <summary>
    /// Round 5 — a failure of the PRIMARY identity query refuses the whole
    /// resolution; it never downgrades to a weaker identity. There is no
    /// legacy 64-bit path left to fall back to, and this proves the
    /// absence behaviourally rather than by reading the source.
    /// </summary>
    /// <remarks>
    /// The round-4 fallback was per-CALL, not the per-host capability
    /// selection its record claimed: ANY transient failure of
    /// <c>FileIdInfo</c> silently downgraded that one read to the
    /// non-unique <c>nFileIndex</c> — on ReFS a fail-open, arriving
    /// exactly when something was already wrong. The fallback is deleted:
    /// the constraint is the FILESYSTEM, not the OS version, so supported
    /// vault volumes are NTFS/ReFS and one that does not answer
    /// <c>FileIdInfo</c> refuses every media open — a recorded fail-CLOSED
    /// limitation, deliberately preferred to a weaker identity.
    /// Mutation-verified: reintroducing ANY fallback arm makes the injected
    /// failure resolve successfully again and fails this fact.
    /// </remarks>
    [Fact]
    public void IdentityQueryFailureRefusesRatherThanDowngrading()
    {
        string dir = Path.Combine(_fixture.Root, "idfail");
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "shot.png"), [0x89, 0x50, 0x4E, 0x47]);

        // The premise: without injection this media resolves and opens.
        // Without this the fact could pass because the path was never
        // openable in the first place.
        Assert.NotNull(CanvasMediaPolicy.ResolveInsideVault(_fixture.Root, "idfail/shot.png"));

        var launched = new List<string>();
        try
        {
            CanvasMediaPolicy.FailIdentityQueryForTests = true;

            // The identity primitive itself yields NOTHING — not a
            // weaker id.
            Assert.Null(
                CanvasMediaPolicy.IdentityForTests(Path.Combine(dir, "shot.png")));
            // The containment flow refuses outright...
            Assert.Null(
                CanvasMediaPolicy.ResolveInsideVault(_fixture.Root, "idfail/shot.png"));
            // ...and nothing is ever handed to the shell.
            Assert.False(CanvasMediaPolicy.OpenMediaInVault(
                _fixture.Root, "idfail/shot.png", target =>
                {
                    launched.Add(target);
                    return true;
                }));
            Assert.Empty(launched);
        }
        finally
        {
            CanvasMediaPolicy.FailIdentityQueryForTests = false;
        }

        // And the injection is reversible — the gate still works after,
        // so the refusal above was the injection and not a broken fixture.
        Assert.NotNull(CanvasMediaPolicy.ResolveInsideVault(_fixture.Root, "idfail/shot.png"));
    }

    /// <summary>
    /// Round 4 #3 — a valid in-vault media file 70 directories deep OPENS.
    /// The reparse-cycle bound (<c>ResolveRounds=64</c>) was wrongly
    /// applied to the LEXICAL parent walk, refusing legitimate media more
    /// than 64 dirs deep — a fail-CLOSED availability bug. The lexical
    /// walk shortens strictly and terminates at the volume root, so a
    /// fixed-point guard suffices and no depth cap belongs on it.
    /// </summary>
    /// <remarks>
    /// Mutation-verified: reinstating a 64-iteration cap on the ancestor
    /// walk makes this file (70 levels down) resolve null and refuse.
    /// </remarks>
    [Fact]
    public void MediaSeventyDirectoriesDeepStillOpens()
    {
        string deep = _fixture.Root;
        for (var level = 0; level < 70; level++)
        {
            deep = Path.Combine(deep, $"d{level}");
        }
        Directory.CreateDirectory(deep);
        File.WriteAllBytes(Path.Combine(deep, "buried.png"), [0x89, 0x50, 0x4E, 0x47]);

        string relative = Path.GetRelativePath(_fixture.Root, Path.Combine(deep, "buried.png"));
        string? resolved = CanvasMediaPolicy.ResolveInsideVault(_fixture.Root, relative);

        Assert.NotNull(resolved);
        Assert.Equal(
            CanvasMediaPolicy.IdentityForTests(Path.Combine(deep, "buried.png")),
            CanvasMediaPolicy.IdentityForTests(resolved!));

        // And it launches by the identity gate all the way down.
        string? handed = null;
        Assert.True(CanvasMediaPolicy.OpenMediaInVault(
            _fixture.Root, relative, target => { handed = target; return true; }));
        Assert.NotNull(handed);
    }

    /// <summary>The root identity query also crosses the native path
    /// boundary. A vault whose own ordinary absolute path exceeds MAX_PATH
    /// must work without depending on the host's long-path registry policy.</summary>
    [Fact]
    public void MediaOpensWhenTheVaultRootItselfRequiresAnExtendedPath()
    {
        string deepRoot = _fixture.Root;
        for (int level = 0; level < 70; level++)
        {
            deepRoot = Path.Combine(deepRoot, $"d{level}");
        }
        Assert.True(deepRoot.Length >= 260);
        Directory.CreateDirectory(deepRoot);
        string leaf = Path.Combine(deepRoot, "photo.png");
        File.WriteAllBytes(leaf, [0x89, 0x50, 0x4E, 0x47]);

        string? resolved = CanvasMediaPolicy.ResolveInsideVault(deepRoot, "photo.png");
        Assert.NotNull(resolved);
        Assert.Equal(CanvasMediaPolicy.IdentityForTests(leaf),
            CanvasMediaPolicy.IdentityForTests(resolved!));
        string? handed = null;
        Assert.True(CanvasMediaPolicy.OpenMediaInVault(deepRoot, "photo.png",
            target => { handed = target; return true; }));
        Assert.Equal(resolved, handed);
    }

    /// <summary>
    /// Containment is decided by IDENTITY, so two adjacent directories
    /// that differ only in case — which a text prefix over an
    /// OrdinalIgnoreCase relative path falsely accepted (codex round-3
    /// defect 3, reachable when per-directory case sensitivity is on) —
    /// are DIFFERENT file objects and do not contain each other's files.
    /// </summary>
    /// <remarks>
    /// The exploit needs per-directory case sensitivity, which is
    /// non-default and needs admin (`fsutil`) to enable, so this pins the
    /// IDENTITY DISTINCTION directly on two genuinely different
    /// directories rather than manufacturing the case-sensitive variant.
    /// The escape a text prefix allowed was to a same-parent adjacent
    /// directory; identity refuses it because the adjacent directory is a
    /// different object. The `fsutil` end-to-end is recorded as manual in
    /// CD-38.
    /// </remarks>
    [Fact]
    public void ContainmentUsesIdentityNotAPrefixOverAdjacentDirectories()
    {
        // Two sibling dirs; a file lives under `vault`. Its resolution
        // must be contained by `vault` and NOT by `other`.
        string vault = Path.Combine(_fixture.Root, "vault");
        string other = Path.Combine(_fixture.Root, "other");
        Directory.CreateDirectory(vault);
        Directory.CreateDirectory(other);
        File.WriteAllBytes(Path.Combine(vault, "cover.png"), [0x89, 0x50, 0x4E, 0x47]);

        // Named relative to its real root: resolves and is contained.
        Assert.NotNull(CanvasMediaPolicy.ResolveInsideVault(vault, "cover.png"));
        // The same physical file, but the vault root passed is the
        // SIBLING: a text prefix that only compared strings would still
        // see `...\vault\cover.png` under `...\other`? No — but the
        // reverse, a file under `other` claimed for `vault`, is the
        // adjacency escape. Pin both directions on identity.
        File.WriteAllBytes(Path.Combine(other, "sneak.png"), [0x89, 0x50, 0x4E, 0x47]);
        // `other/sneak.png` addressed against the `vault` root by walking
        // out and back in — the escape shape.
        Assert.Null(CanvasMediaPolicy.ResolveInsideVault(vault, @"..\other\sneak.png"));
        // And the identities of the two roots genuinely differ, which is
        // what makes the refusal an identity fact and not a text one.
        Assert.NotEqual(
            CanvasMediaPolicy.IdentityForTests(vault),
            CanvasMediaPolicy.IdentityForTests(other));
    }

    /// <summary>
    /// Major-4: the volume-GUID fallback. `GetFinalPathNameByHandle`
    /// with the default DOS-name flag returns ERROR_PATH_NOT_FOUND for a
    /// volume with no drive letter (a folder-mounted volume), so every
    /// target under such a vault resolved null and NO media opened. The
    /// fallback resolves by volume-GUID name instead.
    /// </summary>
    /// <remarks>
    /// A driveless/folder-mounted volume cannot be created unprivileged,
    /// so the end-to-end scenario is recorded as manual in CD-38. What is
    /// pinned here is the PRIMITIVE the fallback depends on: the GUID
    /// resolution returns a well-formed volume-GUID path for an ordinary
    /// file, proving the flag and the P/Invoke work, so the fallback is
    /// not dead code.
    /// </remarks>
    [Fact]
    public void TheVolumeGuidResolutionReturnsAWellFormedPath()
    {
        File.WriteAllBytes(Path.Combine(_fixture.Root, "guid.png"), [0x89, 0x50, 0x4E, 0x47]);
        string? guid = CanvasMediaPolicy.GuidNameForTests(
            Path.Combine(_fixture.Root, "guid.png"));

        Assert.NotNull(guid);
        // \\?\Volume{xxxxxxxx-....}\...  — the device-GUID form.
        Assert.StartsWith(@"\\?\Volume{", guid, StringComparison.Ordinal);
        Assert.EndsWith("guid.png", guid, StringComparison.OrdinalIgnoreCase);
        // It names the same file as the DOS resolution — identity agrees.
        Assert.Equal(
            CanvasMediaPolicy.IdentityForTests(Path.Combine(_fixture.Root, "guid.png")),
            CanvasMediaPolicy.IdentityForTests(guid!));
    }

    /// <summary>
    /// Identity containment accepts a file whose vault ROOT is itself a
    /// junction — which a TEXT prefix rejects, because the resolved
    /// terminal path (through the junction) no longer starts with the
    /// root's own spelling. This is the identity-vs-text discriminator
    /// that needs no privileged filesystem feature: a junction is
    /// unprivileged, and it forces the two answers apart.
    /// </summary>
    /// <remarks>
    /// Mutation-verified: a text-prefix `ReachesRootByIdentity` refuses
    /// this file. The case-sensitive-directory sibling (codex defect 3)
    /// needs per-directory case sensitivity, which is non-default and
    /// needs admin; it is recorded as a manual/bounded residual in CD-38,
    /// and this fact pins the same underlying rule — containment is
    /// identity, not text — through a reproducible construction.
    /// </remarks>
    [Fact]
    public void IdentityContainmentAcceptsAJunctionRootedVaultAtextPrefixWouldReject()
    {
        string real = Path.Combine(_fixture.Root, "real-root");
        Directory.CreateDirectory(real);
        File.WriteAllBytes(Path.Combine(real, "cover.png"), [0x89, 0x50, 0x4E, 0x47]);
        string junctionRoot = Path.Combine(_fixture.Root, "link-root");
        RunCommand($"mklink /J \"{junctionRoot}\" \"{real}\"");
        try
        {
            Assert.True(Directory.Exists(junctionRoot), "the junction root was not created");

            // The vault is opened AT the junction. The file resolves
            // through it to real-root\cover.png, whose path does NOT
            // start with ...\link-root — a text prefix refuses it,
            // identity (both sides resolve to the real dir) accepts it.
            string? resolved = CanvasMediaPolicy.ResolveInsideVault(junctionRoot, "cover.png");
            Assert.NotNull(resolved);
            Assert.Equal(
                CanvasMediaPolicy.IdentityForTests(Path.Combine(real, "cover.png")),
                CanvasMediaPolicy.IdentityForTests(resolved!));

            // And it still launches by the identity gate.
            string? handed = null;
            Assert.True(CanvasMediaPolicy.OpenMediaInVault(
                junctionRoot, "cover.png", target => { handed = target; return true; }));
            Assert.NotNull(handed);
        }
        finally
        {
            try
            {
                if (Directory.Exists(junctionRoot))
                {
                    Directory.Delete(junctionRoot);
                }
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>
    /// The extended (\\?\) form is kept end to end: a vault-root
    /// component with a TRAILING DOT verifies and launches the identity
    /// it checked, not the sibling ShellExecute would renormalize a bare
    /// path to (`vault.` → `vault`).
    /// </summary>
    /// <remarks>
    /// The trailing-dot directory can only be CREATED through the \\?\
    /// prefix (Win32 strips trailing dots), which needs no privilege.
    /// This is the launch-integrity bug codex flagged: verify one string,
    /// launch another.
    /// </remarks>
    [Fact]
    public void ATrailingDotVaultComponentLaunchesTheVerifiedIdentity()
    {
        // Two sibling dirs: `dotdir.` (trailing dot, made via \\?\) and a
        // plain `dotdir` that ShellExecute would renormalize TO. Give
        // them DIFFERENT media so a renormalization is detectable.
        string root = Path.GetFullPath(_fixture.Root);
        string withDot = $@"\\?\{root}\dotdir.";
        string without = Path.Combine(root, "dotdir");
        Directory.CreateDirectory(withDot);
        Directory.CreateDirectory(without);
        File.WriteAllBytes($@"{withDot}\pic.png", [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllBytes(Path.Combine(without, "pic.png"), [0x89, 0x50, 0x4E, 0x47]);

        // A vault ROOTED at the trailing-dot directory, opening its own
        // media. The resolved+launched path must retain the dot.
        string? handed = null;
        bool opened = CanvasMediaPolicy.OpenMediaInVault(
            withDot, "pic.png", target => { handed = target; return true; });

        Assert.True(opened, "the trailing-dot vault refused its own media");
        Assert.NotNull(handed);
        // The launched string is the EXTENDED form — that is what stops
        // ShellExecute renormalizing the dot away. Stripping the prefix
        // (the bug) would hand a bare path ShellExecute collapses to the
        // sibling; this is the deterministic discriminator.
        Assert.StartsWith(@"\\?\", handed, StringComparison.Ordinal);
        Assert.Contains("dotdir.", handed, StringComparison.Ordinal);
        // And it names the dot directory's file, not the sibling — both
        // by identity through the extended spelling.
        Assert.Equal(
            CanvasMediaPolicy.IdentityForTests($@"{withDot}\pic.png"),
            CanvasMediaPolicy.IdentityForTests(handed!));
    }

    /// <summary>
    /// B2 — a request for owner B strands when the presenter rebinds
    /// A→B while the Model is IDENTICAL (both panes share one document),
    /// because OnModelChanged does not fire. The DataContextChanged
    /// trigger delivers it.
    /// </summary>
    [Fact]
    public void ARequestDeliversWhenThePresenterRebindsToItsOwner() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel paneA =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        ((System.Windows.Input.ICommand)workspace.SplitRightCommand).Execute(null);
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel paneB =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        // One document, two owners — the churn shape.
        Assert.Same(paneA.Canvas, paneB.Canvas);

        // A presenter mounted on A, then rebound to B: the Model
        // reference never changes, only the DataContext.
        var surface = new CanvasSurfaceView { DataContext = paneA, Model = paneA.Canvas };
        using var host = Host(surface);

        paneB.Canvas!.RequestFocusLanding(paneB);
        Assert.NotNull(paneB.Canvas.FocusRequest);

        surface.DataContext = paneB;
        host.UpdateLayout();

        // The rebind delivered B's request.
        Assert.Null(paneB.Canvas.FocusRequest);
        Assert.NotNull(FocusedRow(host));
    });

    /// <summary>
    /// The DELIVERY half of the dismissal-fallback story: a bare focus
    /// request — no publish, no open, no other trigger, exactly what
    /// MainWindow's canvas arm raises — lands on the outline row.
    /// </summary>
    /// <remarks>
    /// This does NOT exercise MainWindow's arm (that is not reachable
    /// in-process); it proves the thing the arm relies on. That the arm
    /// actually RAISES the request — and does not merely return bare — is
    /// the two-sided source census
    /// `TheEditorPaneFocusFallbackStandsAsideForACanvasTab`, which
    /// mutation-fails when the raise is removed. Split this way on
    /// purpose: an earlier single fact called `RequestFocusLanding`
    /// itself and so proved nothing about the arm at all (Major-2).
    /// </remarks>
    [Fact]
    public void ABareFocusRequestDeliversWithoutAnyOtherTrigger() => RunSta(() =>
    {
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("board.canvas");
        WorkspaceTabViewModel tab =
            Assert.IsType<WorkspaceTabViewModel>(workspace.ActiveGroup.ActiveTab);
        CanvasDocumentViewModel document =
            Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        var surface = new CanvasSurfaceView { DataContext = tab, Model = document };
        var elsewhere = new TextBox();
        var panel = new StackPanel();
        panel.Children.Add(elsewhere);
        panel.Children.Add(surface);
        using var host = Host(panel);

        // A sheet had focus and is dismissing; focus is nowhere useful.
        Assert.True(
            elsewhere.Focus(),
            "premise: elsewhere refused keyboard focus, so this arrangement never established.");
        Assert.Null(FocusedRow(host));

        // What MainWindow's canvas arm does.
        document.RequestFocusLanding(tab);
        host.UpdateLayout();

        Assert.Null(document.FocusRequest);
        Assert.NotNull(FocusedRow(host));
    });

    /// <summary>
    /// A rename opens the destination ONCE. The re-key loop's
    /// <c>CanvasDocumentFor</c> loads on a miss, so an unconditional
    /// reload after it read the file twice and spoke the degraded-load
    /// sentence twice.
    /// </summary>
    [Fact]
    public void ARenameOfADegradedCanvasAnnouncesTheLoadOnce()
    {
        File.WriteAllText(
            Path.Combine(_fixture.Root, "renameme.canvas"),
            File.ReadAllText(Path.Combine(_fixture.Root, "skipped.canvas")));
        using WorkspaceViewModel workspace = NewWorkspace();
        workspace.OpenPath("renameme.canvas");
        CanvasDocumentViewModel before = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        before.AnnouncerForTests.FlushForTests();
        Assert.Single(_announced);
        _announced.Clear();

        File.Move(
            Path.Combine(_fixture.Root, "renameme.canvas"),
            Path.Combine(_fixture.Root, "renamed-degraded.canvas"));
        workspace.RetargetPath("renameme.canvas", "renamed-degraded.canvas");

        CanvasDocumentViewModel after = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);
        after.AnnouncerForTests.FlushForTests();
        Assert.Equal(CanvasLoadState.Ready, after.State);
        // ONE open, one sentence.
        Assert.Single(_announced);
    }

    // --- B5: the announcer is retired with its document --------------------

    /// <summary>
    /// A coalesced line is a timer holding a rendered string. Closing the
    /// last tab on a canvas the user had just moved around in used to
    /// leave one queued on a retired document, firing ~200 ms later —
    /// the shell speaking about a surface that is gone.
    /// </summary>
    [Fact]
    public void NothingSpeaksAfterTheLastTabClosed() => RunSta(() =>
    {
        var posted = new List<RenderedAnnouncement>();
        using var workspace = new WorkspaceViewModel(
            _session,
            _fixture.Root,
            () => [],
            _ => { },
            startInteractionBackgroundWork: false,
            announceRendered: posted.Add);
        workspace.OpenPath("board.canvas");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(
            workspace.ActiveGroup.ActiveTab!.Canvas);

        // A move, still inside the coalescing window.
        document.SelectNode("evidence");
        Assert.Empty(posted);

        // The last tab closes: the document is retired mid-window.
        ((System.Windows.Input.ICommand)workspace.CloseActiveTabCommand).Execute(null);

        // The queued line is DROPPED, not flushed: the reason to say it
        // (the user is reading that canvas) stopped being true.
        document.AnnouncerForTests.FlushForTests();
        Assert.Empty(posted);

        // And a LATE caller is refused, not merely un-queued. This is
        // the other half of retirement: a path that outlived its
        // document must not reach the dispatcher at all.
        using (DebugAsserts.Suppressed())
        {
            document.AnnouncerForTests.Announce(
                new CanvasA11yEvent.CanvasStatus(new CanvasStatusNote.NoMarks()));
        }
        document.AnnouncerForTests.FlushForTests();
        Assert.Empty(posted);
    });

    // --- A17: the §K budget, in BOTH scheduling modes ------------------------

    /// <summary>
    /// The W4-5 lesson — test the mode users run. Synchronous mode
    /// orders the load body deterministically and makes every
    /// generation guard dead code, so the production arm is the one
    /// that proves the publish path.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LargeCanvasOutlineBuildsUnderBudget(bool synchronousForTests)
    {
        string large = Path.Combine(
            SourceText.RepoRoot(), "crates", "slate-core", "tests", "fixtures",
            "canvas", "large_2000.canvas");
        Assert.True(File.Exists(large), $"the §K fixture is missing at {large}");
        File.Copy(large, Path.Combine(_fixture.Root, "large.canvas"), overwrite: true);

        // #1901: one untimed open, then the median of five, each a fresh
        // document (WallClockBudget says why warm and why the median).
        TimeSpan median = await WallClockBudget.WarmMedianAsync(async () =>
        {
            CanvasDocumentViewModel document = NewDocument("large.canvas", synchronousForTests);
            var clock = Stopwatch.StartNew();
            document.Load();
            if (!synchronousForTests)
            {
                for (int round = 0; round < 20 && document.State == CanvasLoadState.Loading;
                    round++)
                {
                    await document.DrainForTests();
                    await Task.Delay(5);
                }
            }
            clock.Stop();

            Assert.Equal(CanvasLoadState.Ready, document.State);
            Assert.Equal(2000, document.Outline.Count);
            document.Shutdown();
            await document.WhenHandleClosed();
            return clock.Elapsed;
        });

        // 500 ms is the §K interactive budget the mac renderer suite
        // also asserts — a regression that makes opening a 2,000-node
        // canvas non-interactive fails here. The measured figures live
        // in BENCHMARKS.md, taken by CanvasOpenBenchmarks, not by this
        // clock.
        //
        // In the ASYNCHRONOUS arm the number is a CEILING, not a
        // measurement: the drain loop polls at 5 ms, so a load that
        // finished at t=1 ms can be observed as late as t=6 ms and the
        // reading is quantized to that granularity. That is fine for
        // what this asserts — an order of magnitude of headroom — and
        // it is why the elapsed value is never recorded anywhere as a
        // benchmark.
        Assert.True(
            median < OpenBudget,
            $"opening a 2,000-node canvas took {median.TotalMilliseconds:F0} ms, the median of "
            + $"{WallClockBudget.Samples} warm opens (synchronousForTests: {synchronousForTests})");
    }

    /// <summary>The §K interactive budget for the 2,000-node fixture.</summary>
    private static readonly TimeSpan OpenBudget = TimeSpan.FromMilliseconds(500);

    [Fact]
    public void TheOutlineTreeBuildsEveryRowOfTheLargeFixture() => RunSta(() =>
    {
        File.Copy(
            Path.Combine(
                SourceText.RepoRoot(), "crates", "slate-core", "tests", "fixtures",
                "canvas", "large_2000.canvas"),
            Path.Combine(_fixture.Root, "large.canvas"),
            overwrite: true);
        CanvasDocumentViewModel document = NewDocument("large.canvas");
        document.Load();
        // #1901: one untimed projection, then the median of five, each a
        // fresh view (WallClockBudget says why warm and why the median).
        TimeSpan median = WallClockBudget.WarmMedian(() =>
        {
            var clock = Stopwatch.StartNew();
            var view = new CanvasOutlineView { Model = document };
            clock.Stop();
            Assert.Equal(document.Outline.Count, CountLines(view.RootsForTests));
            view.Model = null;
            return clock.Elapsed;
        });

        Assert.True(
            median < OpenBudget,
            $"projecting 2,000 rows took {median.TotalMilliseconds:F0} ms, the median of "
            + $"{WallClockBudget.Samples} warm projections");
        document.Shutdown();
    });

    private static int CountLines(IEnumerable<CanvasOutlineRowViewModel> rows) =>
        rows.Sum(row => 1 + CountLines(row.Children));

    /// <summary>
    /// §E TE-9 (E15, ED-4): a collapse the reader chose survives a
    /// republish. The rebuild tears every row down and the default-open
    /// rule would re-open the group; the view's expansion memory is the
    /// difference between a collapse and a suggestion.
    /// </summary>
    [Fact]
    public void ACollapsedGroupStaysCollapsedAcrossARepublish() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var view = new CanvasOutlineView { Model = document };
        CanvasOutlineRowViewModel grp =
            Assert.Single(view.RootsForTests, row => row.Id == "grp");
        Assert.True(grp.IsExpanded, "a group with members opens by default.");
        grp.IsExpanded = false;

        document.Load();

        CanvasOutlineRowViewModel republished =
            Assert.Single(view.RootsForTests, row => row.Id == "grp");
        Assert.NotSame(grp, republished);
        Assert.False(
            republished.IsExpanded,
            "the republish re-opened a group the reader collapsed (E15).");
        document.Shutdown();
    });

    /// <summary>
    /// §E TE-9 (IE-30): expansion is keyed per INSTALLED SURFACE, not
    /// per document. Two panes share one document; pane A's collapse
    /// must not overwrite pane B's independent expansion intent when a
    /// republish rebuilds both.
    /// </summary>
    [Fact]
    public void TwoPanesKeepIndependentExpansionAcrossOneRepublish() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var paneA = new CanvasOutlineView { Model = document };
        var paneB = new CanvasOutlineView { Model = document };
        Assert.Single(paneA.RootsForTests, row => row.Id == "grp").IsExpanded = false;

        document.Load();

        Assert.False(
            Assert.Single(paneA.RootsForTests, row => row.Id == "grp").IsExpanded,
            "pane A's collapse did not survive its own republish.");
        Assert.True(
            Assert.Single(paneB.RootsForTests, row => row.Id == "grp").IsExpanded,
            "pane A's collapse leaked into pane B — a document-level "
            + "expansion set, which IE-30 forbids.");
        document.Shutdown();
    });


    /// <summary>§G2 TG2-9 (CD-33): a group created EMPTY opens by default
    /// when its first member arrives — the expansion memory records a
    /// reader's choice, and a group with nothing to expand offered none,
    /// so the moved card is never hidden behind a collapse nobody asked
    /// for. A group the reader DID collapse stays collapsed (E15).</summary>
    [Fact]
    public void AGroupCreatedEmptyOpensWhenItsFirstMemberArrives() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var view = new CanvasOutlineView { Model = document };
        document.Selection.ActiveSurface = CanvasSurfaceKind.Outline;

        Assert.NotNull(document.CanvasNewGroup("Zone"));
        CanvasOutlineRowViewModel zone = Assert.Single(
            view.RootsForTests, row => row.IsGroup && row.Name.Contains("Zone", StringComparison.Ordinal));
        Assert.Empty(zone.Children);
        Assert.False(zone.IsExpanded);

        document.SeatSelectionSilently("loose");
        Assert.NotNull(document.CanvasMoveIntoGroup(zone.Id));
        zone = Assert.Single(
            view.RootsForTests, row => row.IsGroup && row.Name.Contains("Zone", StringComparison.Ordinal));
        Assert.Contains(zone.Children, row => row.Id == "loose");
        Assert.True(zone.IsExpanded, "the group that gained its first member stayed collapsed.");

        // The reader's own collapse is remembered across the next republish
        // — on the fixture's roomy group (a fresh group holds one card; a
        // second is refused for want of free space, the verb's own arm).
        CanvasOutlineRowViewModel grp = Assert.Single(view.RootsForTests, row => row.Id == "grp");
        grp.IsExpanded = false;
        document.SeatSelectionSilently("link");
        CanvasOperationOutcome? second = null;
        Assert.NotNull(document.CanvasMoveIntoGroup("grp", completion: outcome => second = outcome));
        grp = Assert.Single(view.RootsForTests, row => row.Id == "grp");
        Assert.True(
            grp.Children.Count(row => !row.IsConnection) == 4,
            "second move outcome: " + second + "; children: " + string.Join(", ", grp.Children.Select(row => row.Id)));
        Assert.False(grp.IsExpanded, "a collapse the reader chose was forgotten (E15).");
        document.Shutdown();
    });

    /// <summary>
    /// §E TE-9 (E15's cause rule, the §C m-5 sibling): a seat
    /// synchronized into a NON-showing outline seats without expanding.
    /// The connection rows still materialize under the selected card —
    /// what is forbidden is CHANGING the expansion bit while another
    /// surface holds the reader, so there is no unwanted bit for the
    /// preservation to faithfully keep.
    /// </summary>
    [Fact]
    public void ASeatSyncedIntoAHiddenOutlineSeatsWithoutExpanding() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var view = new CanvasOutlineView { Model = document };
        document.Selection.ActiveSurface = CanvasSurfaceKind.Table;

        document.SelectNode("question", announce: false);

        CanvasOutlineRowViewModel grp =
            Assert.Single(view.RootsForTests, row => row.Id == "grp");
        CanvasOutlineRowViewModel question =
            Assert.Single(grp.Children, row => row.Id == "question");
        Assert.NotEmpty(question.Children);
        Assert.False(
            question.IsExpanded,
            "a seat on a hidden outline expanded the connection host "
            + "(E15's cause rule).");

        document.Selection.ActiveSurface = CanvasSurfaceKind.Outline;
        document.SelectNode("evidence", announce: false);
        document.SelectNode("question", announce: false);
        Assert.True(
            question.IsExpanded,
            "the SHOWING outline must still open the connection host "
            + "(CD-33).");
        document.Shutdown();
    });

    /// <summary>
    /// §E TE-9 (E16, m7): the supersession happens IN the publication
    /// that accepts the filter answer. A pending focus request naming a
    /// node the answer excludes would otherwise sleep through the
    /// narrowing and land a surprise jump when the filter later cleared.
    /// </summary>
    [Fact]
    public void AFocusRequestForAFilteredOutNodeIsSupersededByTheAnswer()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var owner = new object();
        document.RequestFocusLanding(owner, "loose");
        Assert.NotNull(document.FocusRequest);

        document.FilterText = "question";

        Assert.Equal(CanvasAnswerState.Answered, document.AppliedFilterAnswerForTests);
        Assert.True(
            document.FocusRequest is null,
            "the answer excluded the request's node and the request "
            + "out-slept it (m7).");
        document.Shutdown();
    }

    /// <summary>
    /// §E TE-9 (E16): the supersession is aimed. A request whose node
    /// SURVIVES the answer keeps waiting for a surface to deliver it —
    /// superseding every pending request on any answer would re-open
    /// A14's lost-delivery hole from the other side.
    /// </summary>
    [Fact]
    public void AFocusRequestForASurvivingNodeOutlivesTheAnswer()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        document.RequestFocusLanding(new object(), "question");

        document.FilterText = "question";

        Assert.Equal(CanvasAnswerState.Answered, document.AppliedFilterAnswerForTests);
        Assert.True(
            document.FocusRequest is not null,
            "a surviving node's request must outlive the answer.");
        document.Shutdown();
    }


    /// <summary>A shown, laid-out window: containers exist, focus is
    /// real, and a raised key event has a live PresentationSource.</summary>
    /// <param name="outOfThePointersReach">#2088: the window sits off every
    /// screen, so the real pointer, wherever it rests, never moves over the
    /// board or leaves it.</param>
    private static HostedWindow Host(UIElement content, bool active = true, bool outOfThePointersReach = false)
    {
        var window = new Window
        {
            Content = content,
            Width = 900,
            Height = 700,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        if (outOfThePointersReach)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20_000;
            window.Top = -20_000;
        }

        window.Show();
        if (active)
        {
            WindowActivation.Activate(window);
        }

        window.UpdateLayout();
        return new HostedWindow(window);
    }

    /// <summary>
    /// #2088: a board for a fact on its pointer tooltip, which the fact
    /// drives through the board's pointer seams alone. The real pointer took
    /// part twice in whole runs: the window sat where the desktop put it, so
    /// a resting pointer could move over the board (its hover answers a real
    /// move) or stand where the tooltip opened (the tooltip's chrome holds
    /// the tooltip open on a real enter), and a tooltip the fact expected
    /// closed stayed open. The window sits off every screen, and the
    /// tooltip's chrome takes no pointer, since a popup is kept on a screen
    /// even when its board is not.
    /// </summary>
    private static HostedWindow TooltipBoardHost(CanvasSurfaceView surface)
    {
        HostedWindow host = Host(surface, outOfThePointersReach: true);
        surface.VisualForTests.TooltipChromeForTests.IsHitTestVisible = false;
        return host;
    }

    private sealed class HostedWindow(Window window) : IDisposable
    {
        internal void UpdateLayout() => window.UpdateLayout();

        /// <summary>The window's place and size on the desktop, in device-independent units.</summary>
        internal Rect Bounds => new(window.Left, window.Top, window.ActualWidth, window.ActualHeight);

        internal void Activate() => WindowActivation.Activate(window);

        internal IInputElement? FocusedElement() =>
            System.Windows.Input.FocusManager.GetFocusedElement(window);

        public void Dispose() => window.Close();
    }

    private static void RunSta(Action body) =>
        StaThread.Run(body, TimeSpan.FromSeconds(120), "STA test body timed out.");

    /// <summary>§D TD-6: the third arm is REAL — the persisted or
    /// switched visual surface renders the ready publication through
    /// the engine's installed state (the Ready-integration fact TD-3's
    /// record deferred here), and exactly one projection stays in the
    /// tree with three arms to choose from.</summary>
    [Fact]
    public void TheVisualArmRendersTheReadyPublication() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = Host(surface);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.Engine.Current is not null);

        Assert.Equal(Visibility.Visible, surface.VisualForTests.Visibility);
        Assert.Equal(Visibility.Collapsed, surface.OutlineForTests.Visibility);
        CanvasPresentationState state = Assert.IsType<CanvasPresentationState>(
            surface.VisualForTests.Engine.Current);
        Assert.True(
            state.Source.Loaded is not null,
            "the installed state does not carry the ready publication.");
        Assert.Contains(
            state.Topology.Placements,
            placement => placement.Value.Cell == CanvasPeerCell.Materialized);
        document.Shutdown();
    });

    /// <summary>§H TH-7 (H6, HD-7): the card picker's rows carry the label
    /// class over the SPEAKABLE name — the field the outline reads
    /// (CD-30) — through the one helper, not a fourth composition over
    /// the title.</summary>
    [Fact]
    public void ThePickerRowsCarryTheLabelClassOverSpeakableNames()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        document.SeatSelectionSilently("loose");
        CanvasCardPickerModel picker = document.BuildCardPickerModel();
        CanvasOutlineRow question = document.Outline.First(row => row.NodeId == "question");
        CanvasCardPickerRow row = Assert.Single(picker.Rows, r => r.NodeId == "question");
        Assert.Equal(
            CanvasPhrase.PickerRowLabel(question.Kind, question.SpeakableName, question.GroupPath),
            row.Label);
        Assert.Equal("Text card \"Core question\", in Research", row.Label);
        document.Shutdown();

        // Where the title repeats, the speakable name and the title DIFFER
        // — the committed cycle fixture has two cards titled "Same" — and
        // the label carries the speakable one.
        File.Copy(
            CanvasEndToEndTests.CommittedFixture("cycle.canvas"),
            Path.Combine(_fixture.Root, "cycle.canvas"), overwrite: true);
        CanvasDocumentViewModel cycle = NewDocument("cycle.canvas");
        cycle.Load();
        cycle.SeatSelectionSilently("a");
        CanvasCardPickerModel cyclePicker = cycle.BuildCardPickerModel();
        CanvasOutlineRow renamed = Assert.Single(
            cycle.Outline, r => r.Title == "Same" && r.SpeakableName != r.Title);
        CanvasCardPickerRow renamedRow = Assert.Single(cyclePicker.Rows, r => r.NodeId == renamed.NodeId);
        Assert.Equal(
            CanvasPhrase.PickerRowLabel(renamed.Kind, renamed.SpeakableName, renamed.GroupPath),
            renamedRow.Label);
        Assert.Contains(renamed.SpeakableName, renamedRow.Label);
        Assert.DoesNotContain("\"Same\", in", renamedRow.Label);
        cycle.Shutdown();
    }

    /// <summary>§H TH-7 (H6, IH-42; §W-G row H): the canvas's extent the
    /// renderer fits to is CORE's <c>canvas_bounds</c>, read through the
    /// document under the lease — equal to core's answer on another
    /// handle of the same bytes, and null once the document is shut down
    /// and the lease gone.</summary>
    [Fact]
    public void TheCanvasBoundsAreCoresUnderTheLeaseAndNoneWhenRetired()
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        CanvasRect live = Assert.IsType<CanvasRect>(document.CurrentBounds());

        CanvasOpenInfo twin = _session.OpenCanvas("board.canvas");
        try
        {
            CanvasRect core = Assert.IsType<CanvasRect>(_session.CanvasBounds(twin.Handle));
            Assert.Equal(core, live);
        }
        finally
        {
            _session.CloseCanvas(twin.Handle);
        }
        // The group frame is part of the extent (core's rule), so the
        // bounds reach the group's own top-left, not the first card's.
        Assert.Equal(-40.0, live.X);
        Assert.Equal(-40.0, live.Y);

        document.Shutdown();
        Assert.Null(document.CurrentBounds());
    }

    /// <summary>§H TH-7 (H6, IH-42): Fit Canvas contains and centres core's
    /// bounds under the named rules — the zoom is the smaller of the two
    /// padded ratios clamped to [0.1, 4.0], and the bounds' centre lands
    /// on the view's centre — and answers the fit's context.</summary>
    [Fact]
    public void FitCanvasContainsAndCentresCoresBounds() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = Host(surface);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.Engine.Current is not null);

        CanvasRect bounds = Assert.IsType<CanvasRect>(document.CurrentBounds());
        var outcome = Assert.IsType<CanvasViewportOutcome.Zoomed>(
            surface.VisualForTests.Viewport(CanvasViewportVerb.FitCanvas));
        Assert.Equal(CanvasZoomContext.FitCanvas, outcome.Context);

        CanvasViewportState fitted = surface.VisualForTests.Engine.CommittedViewport;
        double padding = CanvasViewportState.FitPadding;
        double expectedZoom = Math.Clamp(
            Math.Min(
                (fitted.ViewWidth - (padding * 2)) / bounds.Width,
                (fitted.ViewHeight - (padding * 2)) / bounds.Height),
            CanvasViewportState.MinZoom,
            CanvasViewportState.MaxZoom);
        Assert.Equal(expectedZoom, fitted.Zoom, 9);
        Assert.Equal(fitted.ZoomPercent, outcome.Percent);
        // The bounds' centre maps to the view's centre: contained, centred.
        double centreX = (bounds.X + (bounds.Width / 2)) * fitted.Zoom + fitted.PanX;
        double centreY = (bounds.Y + (bounds.Height / 2)) * fitted.Zoom + fitted.PanY;
        Assert.Equal(fitted.ViewWidth / 2, centreX, 6);
        Assert.Equal(fitted.ViewHeight / 2, centreY, 6);
        Assert.True(bounds.X * fitted.Zoom + fitted.PanX >= 0, "the left edge is inside the view");
        Assert.True((bounds.X + bounds.Width) * fitted.Zoom + fitted.PanX <= fitted.ViewWidth, "the right edge is inside the view");
        document.Shutdown();
    });

    /// <summary>§H TH-7 (H6, IH-43; §W-G row I): the renderer's read-only
    /// zoom Value is core's render of <c>CanvasZoom</c> for the committed
    /// percent, minus its single terminal period — at the seed and after a
    /// step.</summary>
    [Fact]
    public void TheZoomValueIsCoresRenderMinusItsPeriod() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = Host(surface);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.Engine.Current is not null);
        AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(surface.VisualForTests);
        var value = (System.Windows.Automation.Provider.IValueProvider)peer.GetPattern(PatternInterface.Value);

        string Expected()
        {
            uint percent = surface.VisualForTests.Engine.CommittedViewport.ZoomPercent;
            string rendered = CanvasAnnouncer.RenderLabel(new CanvasA11yEvent.CanvasZoom(null, percent));
            Assert.EndsWith(".", rendered);
            return rendered[..^1];
        }

        Assert.Equal(Expected(), value.Value);
        Assert.Equal("Zoom 100 percent", value.Value);
        Assert.IsType<CanvasViewportOutcome.Zoomed>(
            surface.VisualForTests.Viewport(CanvasViewportVerb.ZoomIn));
        Assert.Equal(Expected(), value.Value);
        Assert.Equal("Zoom 125 percent", value.Value);
        document.Shutdown();
    });

    /// <summary>§D D14 end to end: a viewport verb through the
    /// presenter seam moves the engine's installed zoom — the
    /// pane-addressed route, no cache consulted.</summary>
    [Fact]
    public void AViewportVerbThroughThePresenterMovesTheInstalledZoom() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = Host(surface);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.Engine.Current is not null);

        // §H TH-5 (IH-39): the REAL renderer answers with what it committed
        // — one zoom step from 1.0 is 125 percent, no context.
        var zoomedOutcome = Assert.IsType<CanvasViewportOutcome.Zoomed>(
            ((ICanvasSurfacePresenter)surface).ViewportCommand(CanvasViewportVerb.ZoomIn));
        Assert.Equal(125u, zoomedOutcome.Percent);
        Assert.Null(zoomedOutcome.Context);
        PumpUntil(() =>
            surface.VisualForTests.Engine.Current is { } zoomed
            && zoomed.Viewport.Zoom > 1.0);
        Assert.Equal(
            1.25,
            surface.VisualForTests.Engine.Current!.Viewport.Zoom,
            precision: 6);
        document.Shutdown();
    });

    /// <summary>Pump until the condition holds or the budget runs out
    /// — the async engine's install rides a pool continuation, so one
    /// drained frame can beat it (the engine battery's own loop, here
    /// for the windowed facts).</summary>
    private static void PumpUntil(Func<bool> condition)
    {
        var budget = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && budget.Elapsed < TimeSpan.FromSeconds(10))
        {
            PumpDispatcher();
            Thread.Yield();
        }
        Assert.True(condition(), "premise: the pumped condition never held.");
    }

    /// <summary>The facts' own pump: run everything queued at Loaded
    /// priority or above — the pass the app gets for free, and the
    /// async engine's install continuations ride it.</summary>
    private static void PumpDispatcher()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        _ = System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private const string LongTitle =
        "A deliberately very long card title that cannot possibly fit on "
        + "two constrained lines of a two-hundred-and-forty-pixel card at "
        + "any believable text scale, existing purely to be truncated";

    private const string LongLabel =
        "a connection label far too long to fit in one chip of two hundred canvas units at any zoom";

    private static string ChipCard(string id, string text, int x, int y) =>
        "{\"id\":\"" + id + "\",\"type\":\"text\",\"text\":\"" + text + "\",\"x\":" + x + ",\"y\":" + y
        + ",\"width\":240,\"height\":140}";

    private static string ChipEdge(string id, string from, string to, string label) =>
        "{\"id\":\"" + id + "\",\"fromNode\":\"" + from + "\",\"toNode\":\"" + to + "\",\"toEnd\":\"arrow\",\"label\":\"" + label + "\"}";

    private void WriteChipCanvas(string name, string[] nodes, string[] edges) => File.WriteAllText(
        Path.Combine(_fixture.Root, name),
        "{\"nodes\":[" + string.Join(",", nodes) + "],\"edges\":[" + string.Join(",", edges) + "]}");

    /// <summary>The boxes the chips layer drew, in paint order (view coordinates).</summary>
    private static List<Rect> ChipBoxes(CanvasRendererView renderer)
    {
        var boxes = new List<Rect>();
        if (renderer.ChipsDrawingForTests is not System.Windows.Media.DrawingGroup layer)
        {
            return boxes;
        }
        foreach (System.Windows.Media.Drawing chip in layer.Children)
        {
            Rect? box = null;
            void Walk(System.Windows.Media.Drawing drawing)
            {
                if (drawing is System.Windows.Media.DrawingGroup group)
                {
                    foreach (System.Windows.Media.Drawing child in group.Children)
                    {
                        Walk(child);
                    }
                }
                else if (box is null && drawing is System.Windows.Media.GeometryDrawing { Geometry: System.Windows.Media.RectangleGeometry rectangle })
                {
                    box = rectangle.Rect;
                }
            }
            Walk(chip);
            if (box is { } found)
            {
                boxes.Add(found);
            }
        }
        return boxes;
    }

    private static Point CentreOf(Rect rect) => new(rect.X + (rect.Width / 2), rect.Y + (rect.Height / 2));

    /// <summary>Opens a canvas on a hosted visual board and waits for its first install.</summary>
    private (CanvasDocumentViewModel Document, CanvasSurfaceView Surface, HostedWindow Host) OpenChipBoard(string name)
    {
        CanvasDocumentViewModel document = NewDocument(name);
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        HostedWindow host = TooltipBoardHost(surface);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.Engine.Current is { Source.Loaded: not null } state && state.Viewport.ViewWidth > 0);
        surface.VisualForTests.Engine.CommitViewport(view => view.WithZoom(1, 0, 0).PannedTo(0, 0));
        // The board's landing seats a card, and a seated truncated card shows its title by the
        // keyboard trigger, which outranks the pointer: the pointer facts start with no seat.
        document.SeatSelectionSilently(null);
        PumpUntil(() => surface.VisualForTests.Engine.Current is { Selection: null } state
            && state.Viewport.SameGeometry(surface.VisualForTests.Engine.CommittedViewport));
        return (document, surface, host);
    }

    /// <summary>#2088: the chip facts' board is out of the real pointer's reach: its window lies
    /// off every screen of the desktop, and its tooltip's chrome takes no pointer.</summary>
    [Fact]
    public void TheChipFactsBoardIsOutOfTheRealPointersReach() => RunSta(() =>
    {
        WriteChipCanvas("chipreach.canvas", [ChipCard("a", "A", 0, 0), ChipCard("b", "B", 600, 0)], [ChipEdge("e1", "a", "b", LongLabel)]);
        (CanvasDocumentViewModel document, CanvasSurfaceView surface, HostedWindow host) = OpenChipBoard("chipreach.canvas");
        using (host)
        {
            var desktop = new Rect(
                SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth,
                SystemParameters.VirtualScreenHeight);
            Assert.False(host.Bounds.IntersectsWith(desktop), $"the chip board's window at {host.Bounds} lies on the desktop at {desktop}.");
            Assert.False(surface.VisualForTests.TooltipChromeForTests.IsHitTestVisible, "the chip board's tooltip takes the real pointer.");
        }
        document.Shutdown();
    });

    /// <summary>Plan 47 CB-36 (#1721, the owner's answer 3): the pointer on a cut-off chip shows the
    /// connection's full label in the board's tooltip, flush below the chip, and Esc's surface
    /// rung dismisses it; an install with the pointer still keeps it dismissed.</summary>
    [Fact]
    public void HoveringACutOffChipShowsItsFullLabelBelowItAndEscDismissesIt() => RunSta(() =>
    {
        WriteChipCanvas("chiptip.canvas", [ChipCard("a", "A", 0, 0), ChipCard("b", "B", 600, 0)], [ChipEdge("e1", "a", "b", LongLabel)]);
        (CanvasDocumentViewModel document, CanvasSurfaceView surface, HostedWindow host) = OpenChipBoard("chiptip.canvas");
        using (host)
        {
            Rect chip = Assert.Single(ChipBoxes(surface.VisualForTests));

            surface.VisualForTests.PointerMovedForTests(CentreOf(chip));

            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "the pointer on a cut-off chip did not open the tooltip.");
            Assert.Equal(LongLabel, surface.VisualForTests.TooltipTextForTests);
            Assert.Equal(chip.Left, surface.VisualForTests.TooltipOffsetForTests.X, 1);
            Assert.Equal(chip.Bottom, surface.VisualForTests.TooltipOffsetForTests.Y, 1);
            Assert.True(((ICanvasSurfacePresenter)surface).DismissTransientRegion(), "Esc's surface rung did not consume the chip's tooltip.");
            Assert.False(surface.VisualForTests.TooltipIsOpenForTests, "the tooltip survived its own dismissal.");
            // An install that leaves the chip under the still pointer (half a pixel of pan).
            surface.VisualForTests.Engine.CommitViewport(view => view.PannedTo(0.5, 0));
            PumpUntil(() => surface.VisualForTests.Engine.Current!.Viewport.SameGeometry(surface.VisualForTests.Engine.CommittedViewport));
            Assert.False(surface.VisualForTests.TooltipIsOpenForTests, "an install brought back the tooltip Esc dismissed.");
        }
        document.Shutdown();
    });

    /// <summary>Plan 47 CB-36 (the owner's answer 3): a chip that fits has no tooltip, and a fitting
    /// chip over a truncated card takes the pointer from the card, so neither shows.</summary>
    [Fact]
    public void AChipThatFitsShowsNoTooltipEvenOverATruncatedCard() => RunSta(() =>
    {
        WriteChipCanvas("chipfits.canvas", [ChipCard("long", LongTitle, 0, 0), ChipCard("b", "B", 600, 0)],
            [ChipEdge("e1", "long", "long", "ok"), ChipEdge("e2", "b", "b", "fits")]);
        (CanvasDocumentViewModel document, CanvasSurfaceView surface, HostedWindow host) = OpenChipBoard("chipfits.canvas");
        using (host)
        {
            List<Rect> chips = ChipBoxes(surface.VisualForTests);
            Assert.Equal(2, chips.Count);

            surface.VisualForTests.PointerMovedForTests(CentreOf(chips[1]));
            Assert.False(surface.VisualForTests.TooltipIsOpenForTests, "a chip that fits opened a tooltip.");
            surface.VisualForTests.PointerMovedForTests(CentreOf(chips[0]));
            Assert.False(
                surface.VisualForTests.TooltipIsOpenForTests,
                $"the pointer on a fitting chip over a truncated card opened \"{surface.VisualForTests.TooltipTextForTests}\".");
        }
        document.Shutdown();
    });

    /// <summary>Plan 47 CB-36: a cut-off chip over a truncated card takes the pointer: its label
    /// shows, not the card's title; and a card and a connection that share an id never mix.</summary>
    [Fact]
    public void AChipOverATruncatedCardWinsTheHoverAndSharedIdsNeverMix() => RunSta(() =>
    {
        WriteChipCanvas("chipover.canvas",
            [ChipCard("x", LongTitle, 0, 0), ChipCard("p", "P", 0, 400), ChipCard("q", "Q", 600, 400)],
            [ChipEdge("loop", "x", "x", LongLabel), ChipEdge("x", "p", "q", LongLabel + " too")]);
        (CanvasDocumentViewModel document, CanvasSurfaceView surface, HostedWindow host) = OpenChipBoard("chipover.canvas");
        using (host)
        {
            List<Rect> chips = ChipBoxes(surface.VisualForTests);
            Assert.Equal(2, chips.Count);

            surface.VisualForTests.PointerMovedForTests(CentreOf(chips[0]));
            Assert.Equal(LongLabel, surface.VisualForTests.TooltipTextForTests);
            surface.VisualForTests.PointerMovedForTests(CentreOf(chips[1]));
            Assert.Equal(LongLabel + " too", surface.VisualForTests.TooltipTextForTests);
            surface.VisualForTests.PointerMovedForTests(new Point(10, 10));
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "premise: the truncated card \"x\" opened nothing.");
            Assert.Equal(LongTitle, surface.VisualForTests.TooltipTextForTests);
        }
        document.Shutdown();
    });

    /// <summary>Plan 47 CB-36: a chip's tooltip keeps the board's popup rules: a hidden board, a
    /// modal surface and an inactive window each hide it, and it comes back with them.</summary>
    [Fact]
    public void AChipTooltipFollowsTheBoardsPopupRules() => RunSta(() =>
    {
        WriteChipCanvas("chipgate.canvas", [ChipCard("a", "A", 0, 0), ChipCard("b", "B", 600, 0)], [ChipEdge("e1", "a", "b", LongLabel)]);
        (CanvasDocumentViewModel document, CanvasSurfaceView surface, HostedWindow host) = OpenChipBoard("chipgate.canvas");
        using (host)
        {
            Rect chip = Assert.Single(ChipBoxes(surface.VisualForTests));
            surface.VisualForTests.PointerMovedForTests(CentreOf(chip));
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "premise: the chip's tooltip did not open.");

            document.ShowSurface(CanvasSurfaceKind.Outline);
            host.UpdateLayout();
            PumpUntil(() => !surface.VisualForTests.IsVisible);
            Assert.False(surface.VisualForTests.TooltipIsOpenForTests, "the hidden board's chip tooltip is still on screen.");
            document.ShowSurface(CanvasSurfaceKind.Visual);
            host.UpdateLayout();
            PumpUntil(() => surface.VisualForTests.IsVisible);
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "showing the board again did not bring the chip's tooltip back.");

            Func<bool> overlayWas = CanvasSurfaceView.ShellOverlayIsOpen;
            try
            {
                CanvasSurfaceView.ShellOverlayIsOpen = static () => true;
                CanvasSurfaceView.RaiseShellOverlayChanged();
                Assert.False(surface.VisualForTests.TooltipIsOpenForTests, "the chip's tooltip is still over the sheet.");
            }
            finally
            {
                CanvasSurfaceView.ShellOverlayIsOpen = overlayWas;
                CanvasSurfaceView.RaiseShellOverlayChanged();
            }
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "closing the sheet did not bring the chip's tooltip back.");

            Window window = Window.GetWindow(surface);
            WindowActivation.Deactivate(window);
            Assert.False(surface.VisualForTests.TooltipIsOpenForTests, "the chip's tooltip stayed above other applications.");
            WindowActivation.Activate(window);
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "coming back did not bring the chip's tooltip back.");
        }
        document.Shutdown();
    });

    /// <summary>Plan 47 CB-36 (contract 34 ID-9's becomes-invalid arm): a chip's tooltip closes at
    /// the install that makes its content invalid: the label edited until it fits, the connection
    /// deleted, or the board panned until the connection leaves the window.</summary>
    [Theory]
    [InlineData("edited to fit")]
    [InlineData("deleted")]
    [InlineData("panned away")]
    public void AChipTooltipClosesWhenItsContentStopsBeingValid(string change) => RunSta(() =>
    {
        WriteChipCanvas("chipgone.canvas", [ChipCard("a", "A", 0, 0), ChipCard("b", "B", 600, 0)], [ChipEdge("e1", "a", "b", LongLabel)]);
        (CanvasDocumentViewModel document, CanvasSurfaceView surface, HostedWindow host) = OpenChipBoard("chipgone.canvas");
        using (host)
        {
            Rect chip = Assert.Single(ChipBoxes(surface.VisualForTests));
            surface.VisualForTests.PointerMovedForTests(CentreOf(chip));
            surface.VisualForTests.PointerOntoTheTooltipForTests();
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "premise: the pointer on the chip's tooltip did not keep it open.");

            switch (change)
            {
                case "edited to fit":
                    _ = document.CanvasEditConnection("e1", "ok", CanvasConnectionDirection.ToTarget);
                    break;
                case "deleted":
                    _ = document.CanvasDeleteConnection("e1");
                    break;
                default:
                    surface.VisualForTests.Engine.CommitViewport(view => view.PannedTo(-60_000, -60_000));
                    break;
            }

            PumpUntil(() => !surface.VisualForTests.TooltipIsOpenForTests);
        }
        document.Shutdown();
    });

    /// <summary>Plan 47 CB-36: a republish of the same canvas (a watcher's reload) with the pointer
    /// still on a cut-off chip keeps the chip's tooltip and its text.</summary>
    [Fact]
    public void ARepublishKeepsAChipTooltipUnderAStillPointer() => RunSta(() =>
    {
        WriteChipCanvas("chipreload.canvas", [ChipCard("a", "A", 0, 0), ChipCard("b", "B", 600, 0)], [ChipEdge("e1", "a", "b", LongLabel)]);
        (CanvasDocumentViewModel document, CanvasSurfaceView surface, HostedWindow host) = OpenChipBoard("chipreload.canvas");
        using (host)
        {
            Rect chip = Assert.Single(ChipBoxes(surface.VisualForTests));
            surface.VisualForTests.PointerMovedForTests(CentreOf(chip));
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "premise: the chip's tooltip did not open.");
            CanvasPublication before = document.AppliedPublication!;

            WriteChipCanvas("chipreload.canvas",
                [ChipCard("a", "A", 0, 0), ChipCard("b", "B", 600, 0), ChipCard("c", "C", 0, 600)],
                [ChipEdge("e1", "a", "b", LongLabel)]);
            Task reload = document.ReloadAsync();
            PumpedDispatcher.PumpUntilDrained(reload, TimeSpan.FromSeconds(10));
            PumpUntil(() => !ReferenceEquals(document.AppliedPublication, before)
                && ReferenceEquals(surface.VisualForTests.Engine.Current!.Source, document.AppliedPublication));

            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "the republish closed the chip's tooltip under a still pointer.");
            Assert.Equal(LongLabel, surface.VisualForTests.TooltipTextForTests);
        }
        document.Shutdown();
    });

    /// <summary>Plan 47 CB-36: with the pointer resting on a chip's tooltip, moving the board to
    /// another canvas closes the tooltip at once, and the other canvas's connection that shares the
    /// id, cut off too, never shows its label in it.</summary>
    [Fact]
    public void ARebindClosesAChipTooltipAndNeverShowsAnotherCanvassLabel() => RunSta(() =>
    {
        const string Elsewhere = LongLabel + " on another canvas";
        WriteChipCanvas("chipfirst.canvas", [ChipCard("a", "A", 0, 0), ChipCard("b", "B", 600, 0)], [ChipEdge("e1", "a", "b", LongLabel)]);
        WriteChipCanvas("chipsecond.canvas", [ChipCard("a", "A", 0, 0), ChipCard("b", "B", 600, 0)], [ChipEdge("e1", "a", "b", Elsewhere)]);
        (CanvasDocumentViewModel document, CanvasSurfaceView surface, HostedWindow host) = OpenChipBoard("chipfirst.canvas");
        CanvasDocumentViewModel other = NewDocument("chipsecond.canvas");
        other.Load();
        other.ShowSurface(CanvasSurfaceKind.Visual);
        using (host)
        {
            Rect chip = Assert.Single(ChipBoxes(surface.VisualForTests));
            surface.VisualForTests.PointerMovedForTests(CentreOf(chip));
            surface.VisualForTests.PointerOntoTheTooltipForTests();
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "premise: the pointer on the chip's tooltip did not keep it open.");

            surface.Model = other;
            Assert.False(
                surface.VisualForTests.TooltipIsOpenForTests,
                $"the board moved to another canvas and kept \"{surface.VisualForTests.TooltipTextForTests}\" open.");
            host.UpdateLayout();
            PumpUntil(() => ReferenceEquals(surface.VisualForTests.InstalledDocument, other)
                && surface.VisualForTests.IsVisible
                && ChipBoxes(surface.VisualForTests).Count == 1);

            Assert.False(
                surface.VisualForTests.TooltipIsOpenForTests,
                $"the other canvas's board shows \"{surface.VisualForTests.TooltipTextForTests}\" under no pointer.");
        }
        other.Shutdown();
        document.Shutdown();
    });

    /// <summary>Plan 47 CB-36 (Codex round 1): between a rebind and the other canvas's first
    /// install the board still holds the canvas it left. The pointer moving onto that canvas's
    /// chip then shows nothing; once the other canvas installs, the chip now under the pointer
    /// shows its own label.</summary>
    [Fact]
    public void APointerOnThePreviousCanvassChipDuringARebindShowsNothing() => RunSta(() =>
    {
        const string Elsewhere = LongLabel + " on another canvas";
        WriteChipCanvas("chipleft.canvas", [ChipCard("a", "A", 0, 0), ChipCard("b", "B", 600, 0)], [ChipEdge("e1", "a", "b", LongLabel)]);
        WriteChipCanvas("chipnext.canvas", [ChipCard("a", "A", 0, 0), ChipCard("b", "B", 600, 0)], [ChipEdge("e1", "a", "b", Elsewhere)]);
        (CanvasDocumentViewModel document, CanvasSurfaceView surface, HostedWindow host) = OpenChipBoard("chipleft.canvas");
        CanvasDocumentViewModel other = NewDocument("chipnext.canvas");
        other.Load();
        other.ShowSurface(CanvasSurfaceKind.Visual);
        using (host)
        {
            Rect chip = Assert.Single(ChipBoxes(surface.VisualForTests));

            surface.Model = other;
            Assert.True(
                ReferenceEquals(surface.VisualForTests.InstalledDocument, document),
                "premise: the other canvas installed before the pointer moved.");
            surface.VisualForTests.PointerMovedForTests(CentreOf(chip));
            Assert.False(
                surface.VisualForTests.TooltipIsOpenForTests,
                $"the pointer showed \"{surface.VisualForTests.TooltipTextForTests}\" from the canvas the board left.");

            host.UpdateLayout();
            PumpUntil(() => ReferenceEquals(surface.VisualForTests.InstalledDocument, other)
                && surface.VisualForTests.IsVisible
                && ChipBoxes(surface.VisualForTests).Count == 1);
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "the other canvas's chip under the pointer showed nothing.");
            Assert.Equal(Elsewhere, surface.VisualForTests.TooltipTextForTests);
        }
        other.Shutdown();
        document.Shutdown();
    });

    /// <summary>Plan 47 CB-36, found and fixed here (contract 34 D11 and ID-9): with the pointer
    /// resting on a truncated card's tooltip, a title edited until it fits closes the tooltip at the
    /// install. The pointer-on-tooltip branch used to return its old subject unchecked.</summary>
    [Fact]
    public void ATitleEditedToFitClosesItsTooltipUnderThePointer() => RunSta(() =>
    {
        WriteLongTitleCanvas();
        (CanvasDocumentViewModel document, CanvasSurfaceView surface, HostedWindow host) = OpenChipBoard("longtitle.canvas");
        using (host)
        {
            surface.VisualForTests.PointerMovedForTests(new Point(20, 20));
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "premise: hovering the truncated card opened nothing.");
            surface.VisualForTests.PointerOntoTheTooltipForTests();
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "premise: the pointer on the tooltip did not keep it open.");

            // An edit in place, which keeps the board shown; a reload hides it while it loads, and
            // hiding closes the tooltip by the popup's own rules.
            Assert.True(document.CanvasCommitCardEdit("long", "Now short"), "premise: the card edit was refused.");
            PumpUntil(() => surface.VisualForTests.Engine.Current!.Source.Loaded!.Population.SceneByNode["long"].Title == "Now short");

            Assert.False(
                surface.VisualForTests.TooltipIsOpenForTests,
                $"the tooltip still shows \"{surface.VisualForTests.TooltipTextForTests}\" for a title that now fits.");
        }
        document.Shutdown();
    });

    /// <summary>Plan 47 CB-36, found and fixed here: an install that moves a truncated card out from
    /// under a still pointer ends its hover, so its tooltip closes; the hover used to outlive the
    /// card's leaving.</summary>
    [Fact]
    public void AnInstallThatMovesACardFromUnderAStillPointerEndsItsHover() => RunSta(() =>
    {
        WriteLongTitleCanvas();
        (CanvasDocumentViewModel document, CanvasSurfaceView surface, HostedWindow host) = OpenChipBoard("longtitle.canvas");
        using (host)
        {
            surface.VisualForTests.PointerMovedForTests(new Point(20, 20));
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "premise: hovering the truncated card opened nothing.");

            // The card moves 500 units left: still windowed, drawn and truncated, no longer under (20, 20).
            surface.VisualForTests.Engine.CommitViewport(view => view.PannedTo(-500, 0));

            PumpUntil(() => surface.VisualForTests.Engine.Current!.Viewport.SameGeometry(surface.VisualForTests.Engine.CommittedViewport));
            Assert.False(surface.VisualForTests.TooltipIsOpenForTests, "the tooltip outlived the card's leaving the still pointer.");
        }
        document.Shutdown();
    });

    private void WriteLongTitleCanvas() => File.WriteAllText(
        Path.Combine(_fixture.Root, "longtitle.canvas"),
        "{\"nodes\":[{\"id\":\"long\",\"type\":\"text\",\"text\":\""
        + LongTitle
        + "\",\"x\":0,\"y\":0,\"width\":240,\"height\":140},"
        + "{\"id\":\"short\",\"type\":\"text\",\"text\":\"Short\","
        + "\"x\":300,\"y\":0,\"width\":240,\"height\":140}],\"edges\":[]}");

    /// <summary>§D D11 / obligation ID-9, the keyboard half: SELECTING
    /// a truncated card summons the tooltip with the FULL title (cards
    /// are peers, so the arrows' selection is the keyboard's presence),
    /// and Esc dismisses it through the surface rung — DD-3's most
    /// transient, ahead of the interim detail.</summary>
    [Fact]
    public void SelectingATruncatedCardSummonsTheTooltipAndEscDismissesIt() => RunSta(() =>
    {
        WriteLongTitleCanvas();
        CanvasDocumentViewModel document = NewDocument("longtitle.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = Host(surface);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.Engine.Current is not null);

        document.SelectNode("long");
        // The legs separately, so a failure names its own leg: the
        // selection must reach the INSTALLED state, and the install's
        // own revalidation must then have opened the tooltip.
        PumpUntil(() =>
            surface.VisualForTests.Engine.Current is { } state
            && state.Selection == "long");
        Assert.True(
            surface.VisualForTests.TooltipIsOpenForTests,
            "the selection reached the installed state but the install's "
            + "revalidation did not open the tooltip: the truncation set "
            + "or the subject rule is the broken leg.");
        Assert.Equal(LongTitle, surface.VisualForTests.TooltipTextForTests);

        Assert.True(
            ((ICanvasSurfacePresenter)surface).DismissTransientRegion(),
            "Esc's surface rung did not consume the open tooltip.");
        Assert.False(
            surface.VisualForTests.TooltipIsOpenForTests,
            "the tooltip survived its own dismissal.");
        document.Shutdown();
    });

    /// <summary>The trigger matrix's departure and persistence arms:
    /// hover opens it, hover leaving with the SELECTION still on the
    /// card keeps it (all-triggers-departed, not first-departure), and
    /// selecting an untruncated card closes it.</summary>
    [Fact]
    public void AHiddenBoardClosesItsTooltipAndShowingItBringsItBack() => RunSta(() =>
    {
        WriteLongTitleCanvas();
        CanvasDocumentViewModel document = NewDocument("longtitle.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = Host(surface);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.Engine.Current is not null);
        document.SelectNode("long");
        PumpUntil(() => surface.VisualForTests.Engine.Current!.Selection == "long");
        Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "premise: the selection did not open it.");

        document.ShowSurface(CanvasSurfaceKind.Outline);
        host.UpdateLayout();
        PumpUntil(() => !surface.VisualForTests.IsVisible);
        Assert.False(surface.VisualForTests.TooltipIsOpenForTests, "the hidden board's popup is still on screen.");

        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.IsVisible);
        Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "showing the board again did not bring it back.");
    });

    /// <summary>#1786: the popup had no brushes, so it drew black in every theme.
    /// It's its own window with no logical parent, so a hosted window can't resolve
    /// the keys; the launched app does, through the application's resources.</summary>
    [Fact]
    public void TheTooltipNamesTheThemesColours() => RunSta(() =>
    {
        var board = new CanvasRendererView();

        Assert.NotEqual(DependencyProperty.UnsetValue, board.TooltipChromeForTests.ReadLocalValue(System.Windows.Controls.Border.BackgroundProperty));
        Assert.NotEqual(DependencyProperty.UnsetValue, board.TooltipChromeForTests.ReadLocalValue(System.Windows.Controls.Border.BorderBrushProperty));
        Assert.NotEqual(
            DependencyProperty.UnsetValue,
            ((System.Windows.Controls.TextBlock)board.TooltipChromeForTests.Child).ReadLocalValue(System.Windows.Controls.TextBlock.ForegroundProperty));
    });

    /// <summary>#1790: a popup is its own topmost window, so it sat on top of a
    /// sheet's fields.</summary>
    [Fact]
    public void AModalSurfaceClosesTheBoardsTooltipAndClosingItBringsItBack() => RunSta(() =>
    {
        WriteLongTitleCanvas();
        CanvasDocumentViewModel document = NewDocument("longtitle.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = Host(surface);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.Engine.Current is not null);
        document.SelectNode("long");
        PumpUntil(() => surface.VisualForTests.Engine.Current!.Selection == "long");
        Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "premise: the selection did not open it.");

        Func<bool> overlayWas = CanvasSurfaceView.ShellOverlayIsOpen;
        try
        {
            CanvasSurfaceView.ShellOverlayIsOpen = static () => true;
            CanvasSurfaceView.RaiseShellOverlayChanged();
            Assert.False(surface.VisualForTests.TooltipIsOpenForTests, "the popup is still over the sheet.");

            CanvasSurfaceView.ShellOverlayIsOpen = overlayWas;
            CanvasSurfaceView.RaiseShellOverlayChanged();
            Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "closing the sheet did not bring it back.");
        }
        finally
        {
            CanvasSurfaceView.ShellOverlayIsOpen = overlayWas;
        }
    });

    /// <summary>#1790: a popup's window is topmost (measured: WS_EX_TOPMOST), so it
    /// stayed above other applications with Slate in the background.</summary>
    [Fact]
    public void LeavingTheWindowClosesTheBoardsTooltipAndComingBackBringsItBack() => RunSta(() =>
    {
        WriteLongTitleCanvas();
        CanvasDocumentViewModel document = NewDocument("longtitle.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = Host(surface);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.Engine.Current is not null);
        document.SelectNode("long");
        PumpUntil(() => surface.VisualForTests.Engine.Current!.Selection == "long");
        Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "premise: the selection did not open it.");
        Window window = Window.GetWindow(surface);

        WindowActivation.Deactivate(window);
        Assert.False(surface.VisualForTests.TooltipIsOpenForTests, "the popup stayed above other applications.");

        WindowActivation.Activate(window);
        Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "coming back did not bring it back.");
    });

    /// <summary>#1790: a vault can finish opening after the reader has switched
    /// applications, so the board arrives in a window already in the background.</summary>
    [Fact]
    public void ABoardLoadedIntoAnInactiveWindowHoldsItsTooltipUntilTheWindowComesBack() => RunSta(() =>
    {
        WriteLongTitleCanvas();
        CanvasDocumentViewModel document = NewDocument("longtitle.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = Host(surface, active: false);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.Engine.Current is not null);
        document.SelectNode("long");
        PumpUntil(() => surface.VisualForTests.Engine.Current!.Selection == "long");

        Assert.False(surface.VisualForTests.TooltipIsOpenForTests, "the popup opened above other applications.");

        host.Activate();

        Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "coming back did not open it.");
    });

    [Fact]
    public void TheTooltipClosesOnlyWhenEveryTriggerHasDeparted() => RunSta(() =>
    {
        WriteLongTitleCanvas();
        CanvasDocumentViewModel document = NewDocument("longtitle.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = TooltipBoardHost(surface);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        PumpUntil(() => surface.VisualForTests.Engine.Current is not null);

        surface.VisualForTests.PointerEnteredForTests("long");
        Assert.True(surface.VisualForTests.TooltipIsOpenForTests, "hover did not summon it.");
        document.SelectNode("long");
        PumpUntil(() => surface.VisualForTests.Engine.Current!.Selection == "long");
        surface.VisualForTests.PointerLeftForTests();
        Assert.True(
            surface.VisualForTests.TooltipIsOpenForTests,
            "the pointer's departure closed a tooltip the SELECTION still "
            + "holds: 1.4.13's persistence is all-triggers-departed.");
        document.SelectNode("short");
        PumpUntil(() => !surface.VisualForTests.TooltipIsOpenForTests);
        document.Shutdown();
    });

    /// <summary>The review round's lifecycle minor, closed: a
    /// renderer's attach subscribes ONE handler and its detach returns
    /// the count to baseline — panes close and reopen without
    /// accumulating.</summary>
    [Fact]
    public void ARendererDetachReturnsTheSubscriberCountToBaseline() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        int baseline = document.PublicationAppliedSubscriberCountForTests;
        var renderer = new CanvasRendererView { Model = document };
        Assert.Equal(baseline + 1, document.PublicationAppliedSubscriberCountForTests);
        renderer.Model = null;
        Assert.Equal(baseline, document.PublicationAppliedSubscriberCountForTests);
        renderer.Shutdown();
        // The renderer's teardown reaches the ENGINE (codoki on this
        // PR caught the missing call): a post-shutdown intake installs
        // nothing into the detached view.
        CanvasPresentationState? parked = renderer.Engine.Current;
        renderer.Engine.OnPublicationApplied(
            CanvasPublication.Seed().WithNeedleIntent("late"));
        Assert.True(
            ReferenceEquals(renderer.Engine.Current, parked),
            "a shut-down renderer's engine installed a late publication.");
        document.Shutdown();
    });

    /// <summary>DS-10: a theme can change with a board on screen, and its retained drawings
    /// hold the brushes they were painted with until a new state installs.</summary>
    [Fact]
    public void AThemeChangeGivesTheBoardANewStateWhileItsLoaded() => RunSta(() =>
    {
        var renderer = new CanvasRendererView();

        // The event is the whole process's, and other facts' editors listen on threads of
        // their own, so this calls what this board has subscribed and nothing else.
        void RaiseThemeChange()
        {
            var raise = (EventHandler?)typeof(ThemeManager)
                .GetField(nameof(ThemeManager.ResourcesChanged), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .GetValue(null);
            foreach (Delegate handler in raise?.GetInvocationList() ?? Array.Empty<Delegate>())
            {
                if (ReferenceEquals(handler.Target, renderer))
                {
                    ((EventHandler)handler)(null, EventArgs.Empty);
                }
            }
        }

        RaiseThemeChange();
        Assert.Equal(0, renderer.Engine.ThemeRevisionForTests);

        var window = new System.Windows.Window
        {
            Content = renderer,
            ShowActivated = false,
            ShowInTaskbar = false,
            Width = 200,
            Height = 200,
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = -20_000,
            Top = -20_000,
        };
        window.Show();
        PumpedDispatcher.Drain();
        RaiseThemeChange();
        Assert.Equal(1, renderer.Engine.ThemeRevisionForTests);

        window.Close();
        PumpedDispatcher.Drain();
        RaiseThemeChange();
        Assert.Equal(1, renderer.Engine.ThemeRevisionForTests);
        renderer.Shutdown();
    });

    /// <summary>The board peer speaks its RATIFIED name (§D D3,
    /// "Canvas visual view") — not the switcher arm's label. The peer
    /// shipped saying "Visual" and only the FlaUI journey noticed;
    /// this is the unit-level tripwire that failure bought. The name is
    /// CORE's (#1276): the spelling the speakable-name allocator reserves
    /// crosses the FFI in <c>CanvasConstants</c>, and the peer speaks that
    /// value rather than a host literal of its own.</summary>
    [Fact]
    public void TheBoardPeerSpeaksItsRatifiedName() => RunSta(() =>
    {
        var renderer = new CanvasRendererView();
        var peer = new CanvasRendererAutomationPeer(renderer);
        Assert.Equal("Canvas visual view", peer.GetName());
        Assert.Equal(SlateUniffiMethods.CanvasConstants().VisualBoardName, peer.GetName());
        Assert.NotEqual(CanvasPhrase.VisualSurfaceLabel, peer.GetName());
        Assert.Equal(
            System.Windows.Automation.Peers.AutomationControlType.Group,
            peer.GetAutomationControlType());
    });

    /// <summary>A COLLAPSED board exposes no child peers, a visible
    /// one exposes its materialized cards (the axe gate's catch: the
    /// hidden board's 0×0 window materialized origin nodes and put
    /// offscreen, pattern-less Buttons in the UIA tree).</summary>
    [Fact]
    public void AHiddenBoardExposesNoChildPeers() => RunSta(() =>
    {
        WriteLongTitleCanvas();
        CanvasDocumentViewModel document = NewDocument("longtitle.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = Host(surface);
        try
        {
            host.UpdateLayout();
            PumpUntil(() => surface.VisualForTests.Engine.Current is not null);
            var peer = Assert.IsType<CanvasRendererAutomationPeer>(
                UIElementAutomationPeer.CreatePeerForElement(surface.VisualForTests));
            Assert.Empty(peer.GetChildren() ?? []);

            document.ShowSurface(CanvasSurfaceKind.Visual);
            host.UpdateLayout();
            PumpUntil(() => surface.VisualForTests.Engine.Current is { } state
                && state.Viewport.SameGeometry(surface.VisualForTests.Engine.CommittedViewport)
                && state.Topology.Placements.Values.Any(placement => placement.Cell == CanvasPeerCell.Materialized));
            PumpDispatcher();
            Assert.NotEmpty(peer.GetChildren() ?? []);
        }
        finally
        {
            surface.VisualForTests.Shutdown();
            document.Shutdown();
        }
    });

    /// <summary>The child's own Visibility still changes while its
    /// ancestor is hidden, even though its effective IsVisible stays false.
    /// The board peer's child policy follows that own Visibility.</summary>
    [Fact]
    public void TheBoardsCachedChildrenFollowOwnVisibilityUnderAHiddenAncestor() => RunSta(() =>
    {
        CanvasDocumentViewModel document = NewDocument("board.canvas");
        document.Load();
        var renderer = new CanvasRendererView { Model = document };
        var ancestor = new Border { Child = renderer };
        using HostedWindow host = Host(ancestor);
        try
        {
            PumpUntil(() => renderer.Engine.Current is { } state
                && state.Viewport.SameGeometry(renderer.Engine.CommittedViewport)
                && state.Topology.Placements.Values.Any(placement => placement.Cell == CanvasPeerCell.Materialized));
            var peer = Assert.IsType<CanvasRendererAutomationPeer>(
                UIElementAutomationPeer.CreatePeerForElement(renderer));
            AutomationPeer[] cards = [.. peer.GetChildren() ?? []];
            Assert.NotEmpty(cards);

            ancestor.Visibility = Visibility.Collapsed;
            host.UpdateLayout();
            Assert.False(renderer.IsVisible);
            Assert.Equal(Visibility.Visible, renderer.Visibility);
            Assert.Equal(cards, peer.GetChildren() ?? []);
            CanvasPresentationState installed = Assert.IsType<CanvasPresentationState>(renderer.Engine.Current);

            renderer.Visibility = Visibility.Collapsed;
            Assert.False(renderer.IsVisible);
            Assert.Empty(peer.GetChildren() ?? []);
            Assert.Same(installed, renderer.Engine.Current);
            renderer.Visibility = Visibility.Visible;
            Assert.False(renderer.IsVisible);
            Assert.Equal(cards, peer.GetChildren() ?? []);
            Assert.Same(installed, renderer.Engine.Current);

            ancestor.Visibility = Visibility.Visible;
            host.UpdateLayout();
            Assert.True(renderer.IsVisible);
            Assert.Equal(cards, peer.GetChildren() ?? []);
        }
        finally
        {
            renderer.Shutdown();
            document.Shutdown();
        }
    });

    /// <summary>A card reached by the board's arrow must have a connected
    /// selection provider even when the client's first child walk happened
    /// before that card materialized. This uses WPF's real cached peer and
    /// connected window root, without resetting the client's child cache.</summary>
    [Fact]
    public void ANewlyMaterializedSelectedCardRemainsReachableThroughTheBoardProvider() => RunSta(() =>
    {
        File.WriteAllText(
            Path.Combine(_fixture.Root, "far-board.canvas"),
            """
            {"nodes":[
              {"id":"question","type":"text","text":"Core question","x":0,"y":0,"width":240,"height":140},
              {"id":"evidence","type":"text","text":"Evidence so far","x":5000,"y":0,"width":220,"height":140}
            ],"edges":[]}
            """);
        CanvasDocumentViewModel document = NewDocument("far-board.canvas");
        var surface = new CanvasSurfaceView { Model = document };
        CanvasRendererView renderer = surface.VisualForTests;
        try
        {
            document.Load();
            document.ShowSurface(CanvasSurfaceKind.Visual);
            // Derive the first near-card state before showing the window.
            // A desktop client may otherwise cache the loading/zero-sized
            // board before this witness can establish its connected seed.
            surface.Measure(new Size(900, 700));
            surface.Arrange(new Rect(0, 0, 900, 700));
            surface.UpdateLayout();
            document.SelectNode("question");
            PumpUntil(() => renderer.Engine.Current is { Selection: "question" } state
                && state.Viewport.SameGeometry(renderer.Engine.CommittedViewport)
                && state.Topology.Placements.ContainsKey(CanvasPeerKey.Card("question"))
                && !state.Topology.Placements.ContainsKey(CanvasPeerKey.Card("evidence")));
            using HostedWindow host = Host(surface);
            host.UpdateLayout();
            PumpUntil(() => renderer.Engine.Current is { Selection: "question" } state
                && state.Viewport.SameGeometry(renderer.Engine.CommittedViewport)
                && state.Topology.Placements.ContainsKey(CanvasPeerKey.Card("question"))
                && !state.Topology.Placements.ContainsKey(CanvasPeerKey.Card("evidence")));

            NativeWindow.RequestUiaRoot(new System.Windows.Interop.WindowInteropHelper(
                Window.GetWindow(renderer) ?? throw new InvalidOperationException("the renderer is not hosted.")).Handle);
            var board = Assert.IsType<CanvasRendererAutomationPeer>(
                UIElementAutomationPeer.CreatePeerForElement(renderer));
            CanvasCardAutomationPeer question = Assert.Single(
                (board.GetChildren() ?? []).OfType<CanvasCardAutomationPeer>());
            Assert.Equal("question", question.Key.Id);
            var selection = (ISelectionProvider)board;
            Assert.NotNull(Assert.Single(selection.GetSelection()));

            Assert.True(renderer.Focus(), "premise: the board refused focus.");
            Assert.True(surface.ProjectionHasFocus, "premise: the board does not hold the arrows.");
            var down = new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(renderer)
                    ?? throw new InvalidOperationException("the renderer has no presentation source."),
                0, System.Windows.Input.Key.Down)
            {
                RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent,
            };
            renderer.RaiseEvent(down);
            Assert.True(down.Handled, "the board did not consume Down through its real key route.");
            PumpUntil(() => renderer.Engine.Current is { Selection: "evidence" } state
                && state.Viewport.SameGeometry(renderer.Engine.CommittedViewport)
                && state.Topology.Placements.TryGetValue(CanvasPeerKey.Card("evidence"), out var placement)
                && placement.Cell == CanvasPeerCell.Materialized);
            PumpDispatcher();

            Assert.Equal("evidence", document.Selection.Selected);
            Assert.True(
                Assert.Single(selection.GetSelection()) is not null,
                "the installed selection is evidence, but WPF could not connect its provider "
                + "through the board's earlier cached child list.");
            CanvasCardAutomationPeer evidence = Assert.Single(
                (board.GetChildren() ?? []).OfType<CanvasCardAutomationPeer>());
            Assert.Equal("evidence", evidence.Key.Id);

            // Visibility changes must refresh the same actual board peer,
            // and a returning, materialized card must keep its identity.
            document.ShowSurface(CanvasSurfaceKind.Outline);
            host.UpdateLayout();
            PumpDispatcher();
            Assert.Empty(board.GetChildren() ?? []);
            document.ShowSurface(CanvasSurfaceKind.Visual);
            host.UpdateLayout();
            PumpDispatcher();
            Assert.Same(evidence, Assert.Single(
                (board.GetChildren() ?? []).OfType<CanvasCardAutomationPeer>()));
            renderer.Engine.CommitViewport(view => view.PannedTo(0, 0));
            PumpUntil(() => renderer.Engine.Current!.Viewport.SameGeometry(renderer.Engine.CommittedViewport));
            PumpDispatcher();
            Assert.Same(question, Assert.Single(
                (board.GetChildren() ?? []).OfType<CanvasCardAutomationPeer>()));
            Assert.Null(evidence.GetPattern(PatternInterface.SelectionItem));
            Assert.NotNull(evidence.GetPattern(PatternInterface.VirtualizedItem));
        }
        finally
        {
            renderer.Shutdown();
            document.Shutdown();
        }
    });

    /// <summary>
    /// Contract 34 D3's retirement rule: the registry holds weak identity
    /// only, and a tombstone lives only while its peer does. Once a client
    /// has created the board peer, every install refreshes its children and
    /// mints a peer for each windowed card. The registry kept all of them,
    /// so the next realization committed every card the board ever windowed
    /// as a retained tombstone, and every derive and draw walked them all.
    /// </summary>
    [Fact]
    public void ARealizationRetainsLivePeersNotEveryCardTheBoardEverWindowed() => RunSta(() =>
    {
        const int Cards = 48;
        WriteRowCanvas(Cards);
        CanvasDocumentViewModel document = NewDocument("row.canvas");
        var surface = new CanvasSurfaceView { Model = document };
        CanvasRendererView renderer = surface.VisualForTests;
        try
        {
            document.Load();
            document.ShowSurface(CanvasSurfaceKind.Visual);
            using HostedWindow host = Host(surface);
            host.UpdateLayout();
            bool Settled() => renderer.Engine.Current is { } state
                && state.Viewport.SameGeometry(renderer.Engine.CommittedViewport);
            PumpUntil(() => Settled() && renderer.Engine.Current!.Topology.Placements.Count > 0);
            ConnectBoardPeer(renderer);

            var windowed = new HashSet<CanvasPeerKey>();
            for (int step = 0; step < Cards; step++)
            {
                double pan = -step * 1000.0;
                renderer.Engine.CommitViewport(view => view.PannedTo(pan, 0));
                PumpUntil(Settled);
                windowed.UnionWith(MaterializedCards(renderer.Engine.Current!));
            }
            Assert.True(windowed.Count == Cards, $"premise: the pan windowed {windowed.Count} of {Cards} cards.");

            // The middle card: off the window, and never in the board's
            // first child list.
            CollectGarbage();
            CanvasPeerKey realizedKey = CanvasPeerKey.Card($"c{Cards / 2}");
            (int retained, int materialized) = RealizeWhileHeld(renderer, realizedKey, Settled);
            Assert.True(
                retained <= materialized + 4,
                $"the realization retained {retained} keys with {materialized} cards materialized; "
                + $"the board windowed {windowed.Count} over the pan. {AutomationListeners()}");

            // Released and windowed out, the realized card's tombstone goes
            // with the next install.
            renderer.Engine.CommitViewport(view => view.PannedTo(-(Cards - 1) * 1000.0, 0));
            PumpUntil(Settled);
            CollectGarbage();
            renderer.Engine.CommitViewport(view => view.PannedTo(-(Cards - 2) * 1000.0, 0));
            var budget = System.Diagnostics.Stopwatch.StartNew();
            while (!(Settled() && !renderer.Engine.Current!.Retained.Contains(realizedKey))
                && budget.Elapsed < TimeSpan.FromSeconds(10))
            {
                PumpDispatcher();
                Thread.Yield();
            }
            Assert.False(
                renderer.Engine.Current!.Retained.Contains(realizedKey),
                $"the released card stayed retained: {renderer.Engine.Current.Retained.Count} keys. "
                + AutomationListeners());
            Assert.DoesNotContain(
                renderer.Engine.Current.Topology.Placements,
                placement => placement.Key == realizedKey);
        }
        finally
        {
            renderer.Shutdown();
            document.Shutdown();
        }

        static IEnumerable<CanvasPeerKey> MaterializedCards(CanvasPresentationState state) =>
            state.Topology.Placements
                .Where(placement => !placement.Key.IsEdge && placement.Value.Cell == CanvasPeerCell.Materialized)
                .Select(placement => placement.Key);

        static string AutomationListeners() =>
            $"StructureChanged listener: {AutomationPeer.ListenerExists(AutomationEvents.StructureChanged)}; "
            + $"UIA clients: {System.Windows.Automation.Provider.AutomationInteropProvider.ClientsAreListening}.";
    });

    /// <summary>A client's first touch: the board peer and one child walk,
    /// out of line so no caller frame keeps those children reachable.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ConnectBoardPeer(CanvasRendererView renderer)
    {
        var board = Assert.IsType<CanvasRendererAutomationPeer>(
            UIElementAutomationPeer.CreatePeerForElement(renderer));
        _ = board.GetChildren();
    }

    /// <summary>Realize a card and hold its peer, as a client keeps what it
    /// realized, until the realization's state is installed. Out of line so
    /// the peer is unreachable once this returns.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (int Retained, int Materialized) RealizeWhileHeld(
        CanvasRendererView renderer, CanvasPeerKey key, Func<bool> settled)
    {
        CanvasBoardAutomationPeer? held = renderer.RealizePeer(key);
        Assert.NotNull(held);
        PumpUntil(() => settled() && renderer.Engine.Current!.Retained.Contains(key));
        CanvasPresentationState state = renderer.Engine.Current!;
        GC.KeepAlive(held);
        return (state.Retained.Count, state.Topology.Placements.Count(placement =>
            !placement.Key.IsEdge && placement.Value.Cell == CanvasPeerCell.Materialized));
    }

    /// <summary>D3: a changed child list raises the container's one
    /// children-invalidated event, and an install that leaves the windowed
    /// cards as they were raises none.</summary>
    [Fact]
    public void TheBoardAnnouncesAChangedChildListOnceAndAnUnchangedOneNever() => RunSta(() =>
    {
        WriteRowCanvas(12);
        CanvasDocumentViewModel document = NewDocument("row.canvas");
        var surface = new CanvasSurfaceView { Model = document };
        CanvasRendererView renderer = surface.VisualForTests;
        try
        {
            document.Load();
            document.ShowSurface(CanvasSurfaceKind.Visual);
            using HostedWindow host = Host(surface);
            host.UpdateLayout();
            bool Settled() => renderer.Engine.Current is { } state
                && state.Viewport.SameGeometry(renderer.Engine.CommittedViewport);
            PumpUntil(() => Settled() && renderer.Engine.Current!.Topology.Placements.Count > 0);
            ConnectBoardPeer(renderer);
            int announced = CanvasRendererAutomationPeer.ChildrenInvalidatedForTests;

            renderer.Engine.CommitViewport(view => view.PannedTo(-10, 0));
            PumpUntil(Settled);
            Assert.Equal(announced, CanvasRendererAutomationPeer.ChildrenInvalidatedForTests);

            renderer.Engine.CommitViewport(view => view.PannedTo(-6_000, 0));
            PumpUntil(Settled);
            Assert.Equal(announced + 1, CanvasRendererAutomationPeer.ChildrenInvalidatedForTests);

            renderer.Visibility = Visibility.Collapsed;
            Assert.Equal(announced + 2, CanvasRendererAutomationPeer.ChildrenInvalidatedForTests);
        }
        finally
        {
            renderer.Shutdown();
            document.Shutdown();
        }
    });

    /// <summary>
    /// #1261: a client that read the board's children before layout reads
    /// every card after it, with no <c>ResetChildrenCache</c>. The first read
    /// is held, not timed: the surface is in no window, so its renderer was
    /// never measured, the engine's committed view keeps the seed's zero
    /// size, and that view windows no card of a grid clear of the origin.
    /// Hosting is the release; the laid-out install refreshes the cached
    /// child list and announces the change once.
    /// </summary>
    [Fact]
    public void TheBoardsChildListReadBeforeLayoutNamesEveryCardAfterItWithoutAReset() => RunSta(() =>
    {
        WriteGridCanvas();
        CanvasDocumentViewModel document = NewDocument("grid.canvas");
        var surface = new CanvasSurfaceView { Model = document };
        CanvasRendererView renderer = surface.VisualForTests;
        try
        {
            document.Load();
            document.ShowSurface(CanvasSurfaceKind.Visual);
            bool Settled() => renderer.Engine.Current is { Source.Loaded: not null } state
                && state.Viewport.SameGeometry(renderer.Engine.CommittedViewport);
            PumpUntil(Settled);

            // The hold: never measured, a zero-sized view, nothing windowed.
            Assert.Equal(0, renderer.ActualWidth);
            Assert.Equal(0, renderer.Engine.CommittedViewport.ViewWidth);
            Assert.Equal(0, renderer.Engine.CommittedViewport.ViewHeight);
            Assert.Equal(Visibility.Visible, renderer.Visibility);
            Assert.Empty(MaterializedCards(renderer.Engine.Current!));

            var board = Assert.IsType<CanvasRendererAutomationPeer>(
                UIElementAutomationPeer.CreatePeerForElement(renderer));
            Assert.Empty(board.GetChildren() ?? []);
            int announced = CanvasRendererAutomationPeer.ChildrenInvalidatedForTests;

            // The release: shown and laid out.
            using HostedWindow host = Host(surface);
            PumpUntil(() => Settled() && MaterializedCards(renderer.Engine.Current!).Count == 9);

            CanvasCardAutomationPeer[] cards = [.. (board.GetChildren() ?? [])
                .Select(peer => Assert.IsType<CanvasCardAutomationPeer>(peer))];
            Assert.Equal(
                Enumerable.Range(0, 9).Select(index => $"Card {index}"),
                cards.Select(card => card.GetName()));
            Assert.Equal(MaterializedCards(renderer.Engine.Current!), cards.Select(card => card.Key));
            Assert.Equal(announced + 1, CanvasRendererAutomationPeer.ChildrenInvalidatedForTests);
        }
        finally
        {
            renderer.Shutdown();
            document.Shutdown();
        }

        // The installed state's materialized cards, in the population's
        // scene order (the board's own child order).
        static List<CanvasPeerKey> MaterializedCards(CanvasPresentationState state) =>
        [
            .. state.Source.Loaded!.Population.SceneNodes
                .Select(node => CanvasPeerKey.Card(node.NodeId))
                .Where(key => state.Topology.Placements.TryGetValue(key, out CanvasPeerPlacement? placement)
                    && placement.Cell == CanvasPeerCell.Materialized),
        ];
    });

    /// <summary>Cards in one row 1,000 units apart: the window and its
    /// margin hold a few at a time.</summary>
    private void WriteRowCanvas(int cards) => File.WriteAllText(
        Path.Combine(_fixture.Root, "row.canvas"),
        "{\"nodes\":[" + string.Join(",", Enumerable.Range(0, cards).Select(index =>
            $"{{\"id\":\"c{index}\",\"type\":\"text\",\"text\":\"Card {index}\","
            + $"\"x\":{index * 1000},\"y\":0,\"width\":200,\"height\":100}}"))
        + "],\"edges\":[]}");

    /// <summary>Nine 200×100 cards in a 3×3 grid clear of the origin: a
    /// zero-sized view windows none of them, and a renderer of at least
    /// 280×180 windows all nine (the window is the view widened by one view
    /// on every side).</summary>
    private void WriteGridCanvas() => File.WriteAllText(
        Path.Combine(_fixture.Root, "grid.canvas"),
        "{\"nodes\":[" + string.Join(",", Enumerable.Range(0, 9).Select(index =>
            $"{{\"id\":\"c{index}\",\"type\":\"text\",\"text\":\"Card {index}\","
            + $"\"x\":{40 + (260 * (index % 3))},\"y\":{40 + (160 * (index / 3))},\"width\":200,\"height\":100}}"))
        + "],\"edges\":[]}");

    private static void CollectGarbage()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    /// <summary>
    /// Contract 34 D5 (#1276): ONE name namespace across the board — the
    /// container, every card and every labelled edge — with the container's
    /// name RESERVED. On D5's fixture built to collide four ways (twin card
    /// titles, twin parallel same-label edges, a card titled like the
    /// container, and a card pre-named with another card's ordinal suffix)
    /// every live peer's Name is its own, and the card titled "Canvas visual
    /// view" answers to core's next free spelling, never to the container's
    /// Name. The twin parallel same-label edges are peers too (#1277): core
    /// names each by its traversal phrase and the second takes the next free
    /// ordinal, so the peers are the container, its four cards and its two
    /// edges.
    /// </summary>
    [Fact]
    public void EveryBoardPeerHasItsOwnNameAndTheContainersNameIsReserved() => RunSta(() =>
    {
        File.WriteAllText(
            Path.Combine(_fixture.Root, "collide.canvas"),
            "{\"nodes\":["
            + "{\"id\":\"twin-a\",\"type\":\"text\",\"text\":\"Twin\",\"x\":0,\"y\":0,\"width\":200,\"height\":100},"
            + "{\"id\":\"twin-b\",\"type\":\"text\",\"text\":\"Twin\",\"x\":260,\"y\":0,\"width\":200,\"height\":100},"
            + "{\"id\":\"twin-2\",\"type\":\"text\",\"text\":\"Twin 2\",\"x\":0,\"y\":160,\"width\":200,\"height\":100},"
            + "{\"id\":\"board\",\"type\":\"text\",\"text\":\"" + CanvasPhrase.VisualBoardName
            + "\",\"x\":260,\"y\":160,\"width\":200,\"height\":100}],"
            + "\"edges\":["
            + "{\"id\":\"e1\",\"fromNode\":\"twin-a\",\"toNode\":\"twin-b\",\"label\":\"echoes\"},"
            + "{\"id\":\"e2\",\"fromNode\":\"twin-a\",\"toNode\":\"twin-b\",\"label\":\"echoes\"}]}");
        CanvasDocumentViewModel document = NewDocument("collide.canvas");
        document.Load();
        var surface = new CanvasSurfaceView { Model = document };
        using HostedWindow host = Host(surface);
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.UpdateLayout();
        var board = new CanvasRendererAutomationPeer(surface.VisualForTests);
        System.Collections.Generic.List<System.Windows.Automation.Peers.AutomationPeer> Children()
        {
            board.ResetChildrenCache();
            return board.GetChildren() ?? [];
        }
        PumpUntil(() => Children().OfType<CanvasCardAutomationPeer>().Count() == 4
            && Children().OfType<CanvasEdgeAutomationPeer>().Count() == 2);

        Dictionary<string, string> cards = Children()
            .OfType<CanvasCardAutomationPeer>()
            .ToDictionary(card => card.Key.Id, card => card.GetName(), StringComparer.Ordinal);
        Assert.Equal(4, cards.Count);
        Assert.True(
            cards["board"] != board.GetName(),
            $"the card titled like the container answers to the container's own Name, "
            + $"\"{board.GetName()}\": the name is not reserved (D5, #1276).");
        Assert.Equal($"{CanvasPhrase.VisualBoardName} 2", cards["board"]);
        Assert.Equal("Twin", cards["twin-a"]);
        Assert.Equal("Twin 3", cards["twin-b"]);
        Assert.Equal("Twin 2", cards["twin-2"]);
        Dictionary<string, string> edges = Children()
            .OfType<CanvasEdgeAutomationPeer>()
            .ToDictionary(edge => edge.Key.Id, edge => edge.GetName(), StringComparer.Ordinal);
        const string Echoes = "Text card \"Twin\" connects to Text card \"Twin 3\", labelled \"echoes\"";
        Assert.Equal(Echoes, edges["e1"]);
        Assert.Equal($"{Echoes} 2", edges["e2"]);

        string[] names = [board.GetName(), .. Children().Select(peer => peer.GetName())];
        Assert.True(
            names.Distinct(StringComparer.Ordinal).Count() == names.Length,
            "two peers on the board answer to one name (D5): " + string.Join(" | ", names));
        document.Shutdown();
    });
}
