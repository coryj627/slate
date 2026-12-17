// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Reading;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W3-3 diagram blocks: the canonical SVG artifact rendered through
/// the hardened W2-3 Svg.Skia path with the core structured
/// description as the entire AT surface (mac contract), source-visible
/// fallbacks for every failure shape, and bounded host decode work.
/// </summary>
public sealed partial class ReadingDiagramTests
{
    /// <summary>
    /// The core rendering path over a REAL vault: a mermaid fence
    /// matches its canonical artifact, renders into a focusable
    /// element whose Name is the structured description VERBATIM
    /// (never composed — mac contract), carries no HelpText (plan 47
    /// CB-20b: the source is spoken on request, never on Tab), and lands
    /// in the landmark index with the trailing-period-stripped
    /// description as landing text.
    /// </summary>
    [Fact]
    public void DiagramRendersAFocusableElementSpeakingTheDescription()
    {
        RunSta(() =>
        {
            using var fixture = FixtureVault.Create(1, "reading-diagram-basic");
            File.WriteAllText(
                Path.Combine(fixture.Root, "note0.md"),
                "# Diagram\n\n```mermaid\nflowchart LR\nA --> B\nB --> C\n```\n");
            using var session = VaultSession.OpenFilesystem(fixture.Root);
            using var cancel = new CancelToken();
            session.ScanInitial(cancel);

            using var tab = new WorkspaceTabViewModel(
                session,
                new WorkspaceTabState(
                    Guid.NewGuid(),
                    new WorkspaceItemState(
                        WorkspaceItemKind.Markdown, "note0.md")),
                startInteractionBackgroundWork: false);
            tab.ToggleViewMode();
            var surface = new ReadingSurface { Model = tab.Reading };
            AwaitDiagramStage(tab.Reading!);

            ReadingDiagramElement element =
                Assert.Single(FindDiagramElements(surface.Document));
            Assert.True(element.Focusable);
            Assert.Equal(
                "Flowchart with 2 steps.",
                System.Windows.Automation.AutomationProperties.GetName(element));
            Assert.Equal(
                string.Empty,
                System.Windows.Automation.AutomationProperties.GetHelpText(element));
            Assert.NotNull(element.Content);

            ReadingLandmark landmark = Assert.Single(
                surface.LandmarksForTests,
                candidate => candidate.Kind == ReadingLandmarkKind.Diagram);
            Assert.Equal("Flowchart with 2 steps", landmark.Text);
        });
    }

    /// <summary>
    /// The unsupported-input fallback carries mac's exact header, the
    /// reason, and the full source IN the text range — and the
    /// zero-size element keeps the (bounded) description Tab-reachable.
    /// </summary>
    [Fact]
    public void UnsupportedDiagramDegradesToSourceInRangeWithHonestHeader()
    {
        RunSta(() =>
        {
            using var fixture = FixtureVault.Create(1, "reading-diagram-unsupported");
            File.WriteAllText(
                Path.Combine(fixture.Root, "note0.md"),
                "```mermaid\nweirdDiagram\nstuff\n```\n");
            using var session = VaultSession.OpenFilesystem(fixture.Root);
            using var cancel = new CancelToken();
            session.ScanInitial(cancel);

            using var tab = new WorkspaceTabViewModel(
                session,
                new WorkspaceTabState(
                    Guid.NewGuid(),
                    new WorkspaceItemState(
                        WorkspaceItemKind.Markdown, "note0.md")),
                startInteractionBackgroundWork: false);
            tab.ToggleViewMode();
            var surface = new ReadingSurface { Model = tab.Reading };
            AwaitDiagramStage(tab.Reading!);

            string text = new System.Windows.Documents.TextRange(
                surface.Document.ContentStart,
                surface.Document.ContentEnd).Text;
            Assert.Contains(
                "Diagram dialect not supported", text, StringComparison.Ordinal);
            Assert.Contains("weirdDiagram", text, StringComparison.Ordinal);

            ReadingDiagramElement element =
                Assert.Single(FindDiagramElements(surface.Document));
            Assert.Null(element.Content);
            Assert.StartsWith(
                "Mermaid diagram, source:",
                System.Windows.Automation.AutomationProperties.GetName(element));
            Assert.Single(
                surface.LandmarksForTests,
                candidate => candidate.Kind == ReadingLandmarkKind.Diagram);
        });
    }

    /// <summary>
    /// Live-source coherence (the W3-4/W3-2 lesson): a same-position
    /// unsaved edit keeps byte containment, and showing the OLD
    /// diagram — or speaking its old description — would be a lie.
    /// The stale case degrades to the live source in range with no
    /// element (mac's unmatched fallback: never a fabricated status).
    /// </summary>
    [Fact]
    public void UnsavedDiagramEditsNeverShowTheStaleDiagram()
    {
        RunSta(() =>
        {
            using var fixture = FixtureVault.Create(1, "reading-diagram-stale");
            File.WriteAllText(
                Path.Combine(fixture.Root, "note0.md"),
                "```mermaid\nflowchart LR\nA --> B\n```\n");
            using var session = VaultSession.OpenFilesystem(fixture.Root);
            using var cancel = new CancelToken();
            session.ScanInitial(cancel);

            using var tab = new WorkspaceTabViewModel(
                session,
                new WorkspaceTabState(
                    Guid.NewGuid(),
                    new WorkspaceItemState(
                        WorkspaceItemKind.Markdown, "note0.md")),
                startInteractionBackgroundWork: false);
            tab.ToggleViewMode();
            var surface = new ReadingSurface { Model = tab.Reading };
            AwaitDiagramStage(tab.Reading!);
            Assert.Single(FindDiagramElements(surface.Document));

            // Same-length, same-position unsaved edit inside the fence.
            tab.EditorDocument!.Replace(
                tab.Text.IndexOf("A --> B", StringComparison.Ordinal), 7, "A --> Z");
            tab.Reading!.Refresh();
            AwaitDiagramStage(tab.Reading!);

            Assert.Empty(FindDiagramElements(surface.Document));
            string text = new System.Windows.Documents.TextRange(
                surface.Document.ContentStart,
                surface.Document.ContentEnd).Text;
            Assert.Contains("A --> Z", text, StringComparison.Ordinal);
            Assert.DoesNotContain("A --> B", text, StringComparison.Ordinal);
            ReadingLandmark landmark = Assert.Single(
                surface.LandmarksForTests,
                candidate => candidate.Kind == ReadingLandmarkKind.Diagram);
            Assert.Contains("A --> Z", landmark.Text, StringComparison.Ordinal);
        });
    }

    /// <summary>Enter at the caret on a diagram block re-reads the
    /// canonical description through the landed vocabulary —
    /// "{description}, diagram." — and Ctrl+Enter answers identically
    /// (diagrams have no braille-analog artifact to read instead).</summary>
    [Fact]
    public void EnterAtTheCaretSpeaksTheDiagramBlock()
    {
        RunSta(() =>
        {
            using var fixture = FixtureVault.Create(1, "reading-diagram-enter");
            File.WriteAllText(
                Path.Combine(fixture.Root, "note0.md"),
                "```mermaid\nflowchart LR\nA --> B\nB --> C\nC --> D\n```\n");
            using var session = VaultSession.OpenFilesystem(fixture.Root);
            using var cancel = new CancelToken();
            session.ScanInitial(cancel);

            var announced = new List<A11yEvent>();
            using var tab = new WorkspaceTabViewModel(
                session,
                new WorkspaceTabState(
                    Guid.NewGuid(),
                    new WorkspaceItemState(
                        WorkspaceItemKind.Markdown, "note0.md")),
                announce: announced.Add,
                startInteractionBackgroundWork: false);
            tab.ToggleViewMode();
            var surface = new ReadingSurface { Model = tab.Reading };
            AwaitDiagramStage(tab.Reading!);

            ReadingLandmark landmark = Assert.Single(
                surface.LandmarksForTests,
                candidate => candidate.Kind == ReadingLandmarkKind.Diagram);
            surface.CaretPosition = landmark.Position;
            Assert.True(surface.TryActivateAtCaret());
            Assert.Equal(
                "Flowchart with 3 steps, diagram.",
                SlateUniffiMethods.A11yRender(Assert.Single(announced)).Text);

            announced.Clear();
            Assert.True(surface.TryActivateAtCaret(brailleRequested: true));
            Assert.Equal(
                "Flowchart with 3 steps, diagram.",
                SlateUniffiMethods.A11yRender(Assert.Single(announced)).Text);
        });
    }

    /// <summary>
    /// A diagram-fetch failure degrades to source-in-range fallbacks
    /// with navigation intact — never a failed projection (the
    /// per-artifact-type degradation contract).
    /// </summary>
    [Fact]
    public void DiagramFetchFailureDegradesToSourceInRange()
    {
        RunSta(() =>
        {
            using var fixture = FixtureVault.Create(1, "reading-diagram-degraded");
            File.WriteAllText(
                Path.Combine(fixture.Root, "note0.md"),
                "```mermaid\nflowchart LR\nA --> B\n```\n");
            using var session = VaultSession.OpenFilesystem(fixture.Root);
            using var cancel = new CancelToken();
            session.ScanInitial(cancel);

            using var tab = new WorkspaceTabViewModel(
                session,
                new WorkspaceTabState(
                    Guid.NewGuid(),
                    new WorkspaceItemState(
                        WorkspaceItemKind.Markdown, "note0.md")),
                startInteractionBackgroundWork: false);
            tab.ToggleViewMode();
            tab.Reading!.DiagramFaultForTests =
                () => new VaultException.Io("diagrams unavailable");
            var surface = new ReadingSurface { Model = tab.Reading };
            AwaitDiagramStage(tab.Reading!);

            Assert.Empty(FindDiagramElements(surface.Document));
            string text = new System.Windows.Documents.TextRange(
                surface.Document.ContentStart,
                surface.Document.ContentEnd).Text;
            Assert.Contains("flowchart LR", text, StringComparison.Ordinal);
            Assert.Single(
                surface.LandmarksForTests,
                candidate => candidate.Kind == ReadingLandmarkKind.Diagram);
        });
    }

    /// <summary>
    /// The projection-wide decode pool bounds AGGREGATE Svg.Skia work
    /// across a chunk of rendered diagrams — decoder entries stop when
    /// the pool drains, and every diagram past that point keeps its
    /// full description (Name) with the honest budget fallback in
    /// range. Override seam keeps the fixture cheap; the production
    /// pool relationship is pinned alongside.
    /// </summary>
    [Fact]
    public void ProjectionPoolBoundsAggregateDiagramDecoding()
    {
        RunSta(() =>
        {
            using var fixture = FixtureVault.Create(1, "reading-diagram-pool");
            File.WriteAllText(
                Path.Combine(fixture.Root, "note0.md"),
                string.Concat(
                    Enumerable.Repeat("```mermaid\nflowchart LR\nA --> B\n```\n\n", 5)));
            using var session = VaultSession.OpenFilesystem(fixture.Root);
            using var cancel = new CancelToken();
            session.ScanInitial(cancel);

            DiagramBlock[] artifacts = session.GetDiagramBlocks("note0.md");
            Assert.Equal(5, artifacts.Length);
            int svgLength = artifacts[0].Svg!.Length;
            Assert.True(svgLength > 0);

            var decoderEntered = new List<int>();
            ReadingDocumentBuilder.DiagramRenderProbeForTests = decoderEntered.Add;
            // A pool sized for exactly two of the five identical SVGs.
            ReadingDocumentBuilder.ProjectionDiagramRenderByteBudgetOverrideForTests =
                (svgLength * 2) + (svgLength / 2);
            try
            {
                using var tab = new WorkspaceTabViewModel(
                    session,
                    new WorkspaceTabState(
                        Guid.NewGuid(),
                        new WorkspaceItemState(
                            WorkspaceItemKind.Markdown, "note0.md")),
                    startInteractionBackgroundWork: false);
                tab.ToggleViewMode();
                var surface = new ReadingSurface { Model = tab.Reading };
                AwaitDiagramStage(tab.Reading!);

                // This harness projects twice (mode toggle, then the
                // surface-bind re-projection); the pool is
                // per-projection by design.
                Assert.InRange(decoderEntered.Count, 2, 4);
                List<ReadingDiagramElement> elements =
                    FindDiagramElements(surface.Document).ToList();
                Assert.Equal(5, elements.Count);
                Assert.Equal(2, elements.Count(element => element.Content is not null));
                Assert.All(elements, element => Assert.Equal(
                    "Flowchart with 1 step.",
                    System.Windows.Automation.AutomationProperties.GetName(element)));
                // WB-20 red-team round 1: the landed renders still draw from
                // the pool, so a re-projection (an edit after the fences)
                // decodes no more than the pool holds.
                tab.EditorDocument!.Insert(tab.EditorDocument.TextLength, "\nAfter the diagrams.\n");
                tab.Reading!.Refresh();
                AwaitDiagramStage(tab.Reading!);
                Assert.Equal(
                    2,
                    FindDiagramElements(surface.Document).Count(element => element.Content is not null));
                // The production pool: four maximal diagrams.
                Assert.Equal(
                    4 * ReadingDocumentBuilder.MaximumRenderedDiagramSvgBytes,
                    ReadingDocumentBuilder.ProjectionDiagramRenderByteBudget);
            }
            finally
            {
                ReadingDocumentBuilder.DiagramRenderProbeForTests = null;
                ReadingDocumentBuilder.ProjectionDiagramRenderByteBudgetOverrideForTests =
                    null;
            }
        });
    }

    /// <summary>
    /// Mac audit #254 L1 analog: an artifact with Ok status but empty
    /// or undecodable SVG bytes routes to the decode-failure fallback
    /// — honest header and reason, description intact — instead of a
    /// blank visual. Exercised through the real builder with a
    /// hand-built artifact (core cannot produce this shape today,
    /// which is exactly why the host must not assume it never will).
    /// </summary>
    [Fact]
    public void OkStatusWithUndecodableSvgFallsBackHonestly()
    {
        RunSta(() =>
        {
            const string source = "flowchart LR\nA --> B\n";
            const string markdown = "```mermaid\n" + source + "```\n";
            ReadingBlock[] blocks = SlateUniffiMethods.ReadingBlocksSource(markdown);
            ReadingBlockInlines[] inlines = SlateUniffiMethods.ReadingInlineSegmentsSource(
                markdown,
                Array.Empty<RenderedCitation>(),
                Array.Empty<OutgoingLink>());
            var model = new List<(ReadingBlock, ReadingBlockInlines)>();
            for (int i = 0; i < blocks.Length; i++)
            {
                model.Add((blocks[i], inlines[i]));
            }
            var artifact = new DiagramBlock(
                Source: source,
                Dialect: DiagramDialect.Mermaid,
                Svg: Array.Empty<byte>(),
                PngFallback: null,
                StructuredDescription: "Flowchart with 1 step.",
                RenderStatus: new DiagramRenderStatus.Ok(),
                Line: 1,
                ByteOffset: (uint)markdown.IndexOf("```", StringComparison.Ordinal));

            ReadingDocumentModel built = ReadingDocumentBuilder.Build(
                model,
                new ReadingListBuildContext(),
                Array.Empty<CodeBlock>(),
                Array.Empty<MathBlock>(),
                new[] { artifact });

            string text = new System.Windows.Documents.TextRange(
                built.Document.ContentStart,
                built.Document.ContentEnd).Text;
            Assert.Contains(
                "Diagram could not be rendered", text, StringComparison.Ordinal);
            Assert.Contains(
                "diagram rendered but image could not be decoded",
                text,
                StringComparison.Ordinal);
            ReadingDiagramElement element =
                Assert.Single(FindDiagramElements(built.Document));
            Assert.Null(element.Content);
            Assert.Equal(
                "Flowchart with 1 step.",
                System.Windows.Automation.AutomationProperties.GetName(element));
        });
    }

    /// <summary>
    /// #1580: a block core stopped at its render time budget arrives as
    /// <c>RenderFailed</c> with core's sentence, and the host shows it
    /// through the failed state it already has: the honest header, core's
    /// reason verbatim and the source in the text range, and the element
    /// speaking the structured description.
    /// </summary>
    [Fact]
    public void ACoreRenderFailedBlockShowsTheHonestHeaderAndCoresReason()
    {
        RunSta(() =>
        {
            const string source = "flowchart LR\nA --> B\n";
            const string markdown = "```mermaid\n" + source + "```\n";
            ReadingBlock[] blocks = SlateUniffiMethods.ReadingBlocksSource(markdown);
            ReadingBlockInlines[] inlines = SlateUniffiMethods.ReadingInlineSegmentsSource(
                markdown,
                Array.Empty<RenderedCitation>(),
                Array.Empty<OutgoingLink>());
            var model = new List<(ReadingBlock, ReadingBlockInlines)>();
            for (int i = 0; i < blocks.Length; i++)
            {
                model.Add((blocks[i], inlines[i]));
            }
            string reason = SlateUniffiMethods.RenderTimeExceededMessage("diagram", 5);
            Assert.Equal(
                "Diagram not drawn: rendering took longer than 5 seconds. The source follows.",
                reason);
            var timedOut = new DiagramBlock(
                Source: source,
                Dialect: DiagramDialect.Mermaid,
                Svg: null,
                PngFallback: null,
                StructuredDescription: "Flowchart with 1 step.",
                RenderStatus: new DiagramRenderStatus.RenderFailed(reason),
                Line: 1,
                ByteOffset: (uint)markdown.IndexOf("```", StringComparison.Ordinal));

            ReadingDocumentModel built = ReadingDocumentBuilder.Build(
                model,
                new ReadingListBuildContext(),
                Array.Empty<CodeBlock>(),
                Array.Empty<MathBlock>(),
                new[] { timedOut });

            string text = new System.Windows.Documents.TextRange(
                built.Document.ContentStart,
                built.Document.ContentEnd).Text;
            // In reading order: the header, core's reason, then the source the
            // reason says follows.
            int header = text.IndexOf("Diagram could not be rendered", StringComparison.Ordinal);
            int said = text.IndexOf(reason, StringComparison.Ordinal);
            int shown = text.IndexOf("A --> B", StringComparison.Ordinal);
            Assert.True(header >= 0, text);
            Assert.True(said > header, text);
            Assert.True(shown > said, text);
            ReadingDiagramElement element =
                Assert.Single(FindDiagramElements(built.Document));
            Assert.Null(element.Content);
            Assert.Equal(
                "Flowchart with 1 step.",
                System.Windows.Automation.AutomationProperties.GetName(element));
        });
    }

    /// <summary>#1581 (plan 45 XB-10b): a rendered diagram whose SVG decode
    /// outlives its budget shows the honest header with core's image
    /// sentence as its reason, not "could not be decoded".</summary>
    [Fact]
    public void ADiagramWhoseSvgDecodeOutlivesTheBudgetShowsCoresReason()
    {
        RunSta(() =>
        {
            (List<(ReadingBlock, ReadingBlockInlines)> model, DiagramBlock rendered) = RenderedFlowchart();

            // The wait reports its budget spent while the decode is parked, so
            // it cannot finish first.
            using var release = new ManualResetEventSlim(false);
            var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
            bool ranOut = false;
            EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
            EditorInteractionCoordinator.SvgDecodeBodyForTests = (_, _) =>
            {
                if (!release.Wait(TimeSpan.FromSeconds(10)))
                {
                    Volatile.Write(ref ranOut, true);
                }
                return null;
            };
            EditorInteractionCoordinator.SvgDecodeWaitForTests = (_, _) => 0x102;
            try
            {
                ReadingDocumentModel built = ReadingDocumentBuilder.Build(
                    model,
                    new ReadingListBuildContext(),
                    Array.Empty<CodeBlock>(),
                    Array.Empty<MathBlock>(),
                    new[] { rendered });
                Assert.False(
                    Volatile.Read(ref ranOut),
                    "the parked decode was to be held across the build, and its 10 s bound ran out before the release");

                string text = new System.Windows.Documents.TextRange(
                    built.Document.ContentStart,
                    built.Document.ContentEnd).Text;
                int header = text.IndexOf("Diagram could not be rendered", StringComparison.Ordinal);
                int said = text.IndexOf(
                    "Image not shown: decoding took longer than 5 seconds.",
                    StringComparison.Ordinal);
                Assert.True(header >= 0, text);
                Assert.True(said > header, text);
                Assert.DoesNotContain("could not be decoded", text, StringComparison.Ordinal);
            }
            finally
            {
                EditorInteractionCoordinator.SvgDecodeWaitForTests = null;
                EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                release.Set();
                Assert.True(SpinWait.SpinUntil(
                    () => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)));
            }
        });
    }

    /// <summary>#1635 (CD19): a diagram whose SVG decode ran out its budget
    /// is not decoded again. The next build of the same artifact shows the
    /// same reason at once. The diagram stage has no deadline of its own;
    /// the memory serves it as it serves embeds.</summary>
    [Fact]
    public void ADiagramWhoseDecodeRanPastItsBudgetIsNotDecodedAgain()
    {
        RunSta(() =>
        {
            (List<(ReadingBlock, ReadingBlockInlines)> model, DiagramBlock rendered) = RenderedFlowchart();
            var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
            var decodes = new ParkedSvgDecodes();
            EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
            EditorInteractionCoordinator.SvgDecodeBodyForTests = decodes.Parked;
            EditorInteractionCoordinator.SvgDecodeWaitForTests = decodes.TimeoutOnceEntered;
            try
            {
                for (int build = 1; build <= 2; build++)
                {
                    ReadingDocumentModel built = ReadingDocumentBuilder.Build(
                        model,
                        new ReadingListBuildContext(),
                        Array.Empty<CodeBlock>(),
                        Array.Empty<MathBlock>(),
                        new[] { rendered });

                    Assert.Equal(1, decodes.Runs);
                    string text = new System.Windows.Documents.TextRange(
                        built.Document.ContentStart,
                        built.Document.ContentEnd).Text;
                    int header = text.IndexOf("Diagram could not be rendered", StringComparison.Ordinal);
                    int said = text.IndexOf(
                        "Image not shown: decoding took longer than 5 seconds.",
                        StringComparison.Ordinal);
                    Assert.True(header >= 0, text);
                    Assert.True(said > header, text);
                }
            }
            finally
            {
                EditorInteractionCoordinator.SvgDecodeWaitForTests = null;
                EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                decodes.Release();
                Assert.True(SpinWait.SpinUntil(
                    () => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)));
            }
            decodes.AssertNoneRanOut();
        });
    }

    /// <summary>#1610 (CB-29): a rendered diagram whose SVG the guard refuses
    /// for its cost shows the honest header with core's cost sentence as its
    /// reason. The outcome is not transient: the guard's verdict is the same
    /// on every refresh. Nothing reaches the decoder.</summary>
    [Fact]
    public void ADiagramWhoseSvgIsRefusedForItsCostShowsCoresSentence()
    {
        RunSta(() =>
        {
            (List<(ReadingBlock, ReadingBlockInlines)> model, DiagramBlock rendered) = RenderedFlowchart();
            // #1581's first row, reproduced by CB-29's step 0 (40.5 s to decode).
            var costly = new DiagramBlock(
                Source: rendered.Source,
                Dialect: rendered.Dialect,
                Svg: System.Text.Encoding.UTF8.GetBytes(SlowSvgDocuments.Generate("A_star_g R=3000 E=13000")),
                PngFallback: null,
                StructuredDescription: rendered.StructuredDescription,
                RenderStatus: new DiagramRenderStatus.Ok(),
                Line: rendered.Line,
                ByteOffset: rendered.ByteOffset);
            var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
            var decodes = new ParkedSvgDecodes();
            EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
            EditorInteractionCoordinator.SvgDecodeBodyForTests = decodes.Ending;
            try
            {
                int pool = ReadingDocumentBuilder.MaximumRenderedDiagramSvgBytes;
                DiagramOutcome.Failed failed = Assert.IsType<DiagramOutcome.Failed>(
                    ReadingDocumentBuilder.ResolveDiagramOutcome(costly, ref pool));
                Assert.Equal("Diagram could not be rendered", failed.Header);
                Assert.Equal("Image not shown: it would take too long to decode.", failed.Reason);
                Assert.False(failed.Transient);

                ReadingDocumentModel built = ReadingDocumentBuilder.Build(
                    model,
                    new ReadingListBuildContext(),
                    Array.Empty<CodeBlock>(),
                    Array.Empty<MathBlock>(),
                    new[] { costly });
                string text = new System.Windows.Documents.TextRange(
                    built.Document.ContentStart,
                    built.Document.ContentEnd).Text;
                int header = text.IndexOf("Diagram could not be rendered", StringComparison.Ordinal);
                int said = text.IndexOf(
                    "Image not shown: it would take too long to decode.", StringComparison.Ordinal);
                Assert.True(header >= 0, text);
                Assert.True(said > header, text);
                Assert.Equal(0, decodes.Runs);
            }
            finally
            {
                EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                Assert.True(SpinWait.SpinUntil(
                    () => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)));
            }
        });
    }

    /// <summary>A one-step flowchart's reading model and its rendered
    /// diagram, an 8x8 SVG.</summary>
    private static (List<(ReadingBlock, ReadingBlockInlines)> Model, DiagramBlock Rendered) RenderedFlowchart()
    {
        const string source = "flowchart LR\nA --> B\n";
        const string markdown = "```mermaid\n" + source + "```\n";
        ReadingBlock[] blocks = SlateUniffiMethods.ReadingBlocksSource(markdown);
        ReadingBlockInlines[] inlines = SlateUniffiMethods.ReadingInlineSegmentsSource(
            markdown,
            Array.Empty<RenderedCitation>(),
            Array.Empty<OutgoingLink>());
        var model = new List<(ReadingBlock, ReadingBlockInlines)>();
        for (int i = 0; i < blocks.Length; i++)
        {
            model.Add((blocks[i], inlines[i]));
        }
        var rendered = new DiagramBlock(
            Source: source,
            Dialect: DiagramDialect.Mermaid,
            Svg: System.Text.Encoding.UTF8.GetBytes(
                "<svg xmlns='http://www.w3.org/2000/svg' width='8' height='8'>"
                + "<rect width='8' height='8' fill='red'/></svg>"),
            PngFallback: null,
            StructuredDescription: "Flowchart with 1 step.",
            RenderStatus: new DiagramRenderStatus.Ok(),
            Line: 1,
            ByteOffset: (uint)markdown.IndexOf("```", StringComparison.Ordinal));
        return (model, rendered);
    }

    /// <summary>The mac tooltip rule verbatim: three lines, spaces,
    /// 120-char cap with ellipsis; empty source yields no tooltip.</summary>
    [Fact]
    public void TooltipPreviewFollowsTheMacRule()
    {
        Assert.Equal(
            "flowchart LR A --> B",
            ReadingDiagramElement.TooltipPreview("flowchart LR\nA --> B"));
        Assert.Equal(string.Empty, ReadingDiagramElement.TooltipPreview("   "));
        string longSource = string.Join(
            '\n', "flowchart LR", new string('a', 200), new string('b', 200));
        string preview = ReadingDiagramElement.TooltipPreview(longSource);
        Assert.Equal(121, preview.Length);
        Assert.EndsWith("…", preview);
    }

    private static IEnumerable<ReadingDiagramElement> FindDiagramElements(
        System.Windows.Documents.FlowDocument document)
    {
        foreach (System.Windows.Documents.Block block in document.Blocks)
        {
            if (block is not System.Windows.Documents.Paragraph paragraph)
            {
                continue;
            }
            foreach (System.Windows.Documents.Inline inline in paragraph.Inlines)
            {
                if (inline is System.Windows.Documents.InlineUIContainer
                    {
                        Child: ReadingDiagramElement element,
                    })
                {
                    yield return element;
                }
            }
        }
    }

    /// <summary>WPF objects require STA; xunit runs MTA. Pumped: the
    /// diagram stage (WB-20) lands through the dispatcher. A fact's two slow
    /// decodes (#1949) fit in its deadline, with room for the rest.</summary>
    private static void RunSta(Action body) =>
        StaThread.RunPumped(
            body, UnhurriedSvgDecodes.LandingWait(2) + TimeSpan.FromSeconds(60), "STA test body timed out.");

    /// <summary>Pumps until <paramref name="model"/>'s diagram stage has
    /// landed (WB-20): a fence's final shape arrives after stage 1.</summary>
    private static void AwaitDiagramStage(ReadingContentViewModel model)
    {
        // The most a stage here decodes is two diagrams
        // (ProjectionPoolBoundsAggregateDiagramDecoding), each maybe slow (#1949).
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !model.DiagramsPendingForTests, UnhurriedSvgDecodes.LandingWait(2)),
            "the diagram stage never landed");
        PumpedDispatcher.Drain();
        Assert.False(model.DiagramStageGateTimedOutForTests);
    }
}
