// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace SlateWindows.AccessibilityTests;

public sealed partial class ShellAccessibilityTests
{
    /// <summary>#2091: the note the diagram Line fact opens. The flowchart's
    /// source ends in "B --> C", which is what its Line reads when its render
    /// fails.</summary>
    private const string DiagramLinesNote =
        "# Line note\n\nBefore the diagrams.\n\n```mermaid\nflowchart LR\nA --> B\nB --> C\n```\n\n"
        + "Between the diagrams.\n\n```mermaid\nweirdDiagram\nstuff\n```\n\nAfter the diagrams.\n";

    /// <summary>#2091: core's description of the flowchart. It names the
    /// flowchart's element whether the render succeeded or failed.</summary>
    private const string DiagramLinesFlowchart = "Flowchart with 2 steps.";

    /// <summary>A pending diagram's name and Line (WD11).</summary>
    private const string DiagramLinesPending = "Diagram, rendering";

    /// <summary>#2091: the diagram Line fact's budget, measured from its start.
    /// Most of its waits are bounded by what is left of this. Six are not:
    /// the files tree row waits a fixed 10 s, <c>AssertItemNamesAreSpeakable</c>
    /// a fixed 15 s, <c>EndDiagramLinesApp</c>'s close up to 10 s, its read of
    /// an exited app's stderr up to 3 s, a count of an app log's render-thread
    /// panics up to 3 s, and <c>WaitForMenuItem</c> spends
    /// the one bound it is handed on three waits in a row. So past the 210 s
    /// mark the fact can still spend the menu's two extra waits (20 s), a tree
    /// row (10 s), the close of the app and its stderr (13 s) and a count
    /// (3 s). The speakable census runs once, early in the first launch. With
    /// the evidence copies that is about 255 to 270 s in all, plus the time UI
    /// Automation calls take, which nothing here bounds. Only a landing that
    /// failed on a time budget relaunches, so only that path reaches the second
    /// launch's waits; every other failed landing ends at the first. That stays
    /// inside the shell gate's 5-minute hang timer (windows.yml,
    /// <c>--blame-hang-timeout 5m</c>).</summary>
    private static readonly TimeSpan DiagramLinesBudget = TimeSpan.FromSeconds(210);

    /// <summary>#2091: the least of the budget a relaunch is started with: a
    /// launch, the open, the stage's 15 s hold and a landing.</summary>
    private static readonly TimeSpan DiagramLinesRetryNeeds = TimeSpan.FromSeconds(60);

    /// <summary>#2153: how long a count of an app log's render-thread panics
    /// keeps trying a log another handle refuses it, so one refused open on a
    /// busy runner does not cost a budget failure its relaunch.</summary>
    private static readonly TimeSpan DiagramLinesLogPatience = TimeSpan.FromSeconds(3);

    /// <summary>#2153: how long the read of an exited app's stderr may take.
    /// A process that inherited the pipe and still runs keeps it open, and
    /// then the read counts as unread.</summary>
    private static readonly TimeSpan DiagramLinesStderrPatience = TimeSpan.FromSeconds(3);

    /// <summary>What may stand at a paragraph's ends besides its words:
    /// whitespace, its break and an embedded element's U+FFFC.</summary>
    private static readonly char[] DiagramLinesParagraphEnds = [' ', '\t', '\r', '\n', '\u00A0', '\uFFFC'];

    private static readonly char[] DiagramLinesBreaks = ['\r', '\n'];

    /// <summary>An embedded element's character in a text range.</summary>
    private const string DiagramLinesObject = "\uFFFC";

    /// <summary>#2153: the header of a diagram that could not be rendered, for
    /// core's failed render and for the app's failed decode alike
    /// (<c>ReadingDocumentBuilder.ResolveDiagramOutcome</c>). Only a landing under
    /// this header may be relaunched.</summary>
    private const string DiagramLinesFailedHeader = "Diagram could not be rendered";

    /// <summary>How much of a failed landing's paragraph a failure message
    /// quotes, so a long source stays readable.</summary>
    private const int DiagramLinesQuotedParagraph = 240;

    /// <summary>
    /// #2153: the render budget sentence a slow runner can give this fixture:
    /// the flowchart's render past core's per-diagram 5 s
    /// (<c>mermaid_renderer_render</c>, diagram.rs). Read through the bindings,
    /// so it is core's own sentence; core's
    /// <c>render_time_exceeded_message_has_its_forms</c> test pins it. Core's
    /// other render budget sentences are left out, since each would forgive
    /// defects. "note" (20 s): the note's deadline starts when its renders do
    /// (<c>render_diagram_blocks_reporting</c>), before the flowchart's wait is
    /// chosen, and the flowchart is the note's first diagram, so its wait is
    /// the per-diagram 5 s. "note" cannot come from slowness here short of a
    /// stall of more than 15 s before that first render starts, and that case
    /// fails at attempt 1: an accepted false failure, red and never a false
    /// green. "busy" (5 s): a render is refused only while two abandoned renders
    /// run on, and core's single-flight cache
    /// (<c>VaultSession::get_diagram_blocks</c>) renders the flowchart once,
    /// while the other diagram's dialect is refused before any render starts.
    /// "starting" (30 s, #2131): the renderer's one-time warm-up past its own
    /// budget, a stall of more than 30 s; the app never lands it, so the next
    /// refresh retries it.
    /// </summary>
    private static string[] DiagramLinesRenderBudgetReasons() =>
    [
        uniffi.slate_uniffi.SlateUniffiMethods.RenderTimeExceededMessage("diagram", 5),
    ];

    /// <summary>
    /// #2153: the decode budget sentence a slow runner can give this fixture:
    /// the flowchart's SVG decode past the app's 5 s
    /// (<c>EditorInteractionCoordinator.SvgDecodeBudgetSeconds</c>). The app
    /// remembers a timed out decode for the life of its process
    /// (<c>EditorInteractionCoordinator.SvgDecodeTimeoutMemory</c>, #1635), so
    /// a relaunch clears it. Pinned by the same core test. The other decode
    /// sentences cannot come from slowness here, so each would only forgive a
    /// defect. "note-images" (20 s): a diagram's SVG decodes with no projection
    /// deadline (<c>ReadingDocumentBuilder.ResolveDiagramOutcome</c> calls the
    /// <c>DecodeImage</c> overload that passes none). "image-busy" (5 s): a
    /// decode is refused only while two abandoned decodes run on or four run
    /// at all, and the note has one SVG. "image-cost": the guard's estimate
    /// from the same bytes, not a timing, so a relaunch gives the same answer.
    /// </summary>
    private static string[] DiagramLinesDecodeBudgetReasons() =>
    [
        uniffi.slate_uniffi.SlateUniffiMethods.RenderTimeExceededMessage("image", 5),
    ];

    /// <summary>
    /// #1708 (plan 47 CB-20, CD12), cross-process: NVDA places the reader on
    /// an embedded element through <c>RangeFromChild</c> and reads the Line
    /// that encloses it. A pending diagram's Line reads "Diagram, rendering"
    /// (on its own line above the source: the owner's answer to Call 1,
    /// "Before the source"); once rendered, its Line reads its description;
    /// a failed diagram's Line reads its source's last line and never its
    /// description (CD12(a)).
    /// </summary>
    /// <remarks>
    /// #2091: a failed render is named by core's description too, so the name
    /// alone does not say the flowchart rendered. Before it reads the rendered
    /// diagram's Line, the fact proves the rendered shape: the flowchart's
    /// enclosing paragraph reads its description and nothing more. #2153: a
    /// failed landing first ends its app, so a render abandoned at its budget,
    /// which runs on and can still panic, has written all it will; once the app
    /// is seen to have exited, the render-thread panics in its app log and its
    /// stderr are counted, and both are kept in the evidence. The landing may
    /// be relaunched only when a time budget stopped it on a slow runner: its
    /// header is "Diagram could not be rendered", its reason is core's sentence
    /// for the flowchart's render or SVG decode past its 5 s, and its app was
    /// seen to exit and its app log and stderr were read and hold no
    /// render-thread panic. Any other failed landing fails at attempt 1, naming
    /// which of those it failed, what the paragraph read, its header, its
    /// reason and the panic count, with no retry line. When at least 60 s of the
    /// budget remain, a budget failure adds a line to
    /// <c>diagram-line-retries.log</c> in the evidence and to the test output,
    /// and is tried once more, in a fresh process on a fresh copy of the vault;
    /// otherwise the premise fails at attempt 1, with no retry line. A fresh
    /// process remembers no earlier render or decode, and a fresh vault has no
    /// saved workspace to reopen the note in reading mode. A second failed
    /// landing ends its app too and fails the premise, naming both attempts'
    /// header and reason and quoting the second's paragraph. Any other failure
    /// after the relaunch names attempt 1's header and reason, then attempt 2's
    /// own message. The gate accepts two residuals: a budget sentence the
    /// product shows without the time having been spent (a regression in its
    /// deadline arithmetic, say) is relaunched like a genuine one, and so is a
    /// runner that is slow only now and then. Either passes when the second
    /// launch renders. It also accepts one false failure: a stall of more than
    /// 15 s before the flowchart's render starts gives it the note's budget
    /// sentence, which fails at attempt 1, red and never a false green. The
    /// stderr is counted with the log because the app can fail to send native
    /// stderr to its log (<c>HostLog.RedirectNativeStderrToAppLog</c>). When
    /// Windows refuses the redirect, the log gets a
    /// <c>NativeStderrRedirectFailed</c> line; when the log cannot be opened,
    /// nothing is written. Either way a panic goes to the redirected stderr
    /// pipe, and the log holds no panic line. An app that did not exit, or a
    /// log or stderr that could not be read, leaves the count unread, and an
    /// unread count is never relaunched.
    /// </remarks>
    [Fact]
    public void ReadingDiagram_LineReadingSpeaksTheDescriptionAndThePlaceholder()
    {
        string testRoot = Path.Combine(Path.GetTempPath(), $"slate-reading-diagram-lines-{Guid.NewGuid():N}");
        string evidence = nameof(ReadingDiagram_LineReadingSpeaksTheDescriptionAndThePlaceholder);
        var spent = Stopwatch.StartNew();
        Func<TimeSpan, TimeSpan> left = bound =>
        {
            TimeSpan rest = DiagramLinesBudget - spent.Elapsed;
            return rest <= TimeSpan.Zero ? TimeSpan.Zero : rest < bound ? rest : bound;
        };
        int attempt = 1;
        Process? process = null;
        try
        {
            process = LaunchDiagramLines(DiagramLinesAttempt(testRoot, attempt));
            if (!HasInteractiveDesktop(process, "reading-diagram-lines"))
            {
                return;
            }

            using var automation = new UIA3Automation();
            Window window = OpenDiagramLinesInReading(process, automation, DiagramLinesAttempt(testRoot, attempt), left);
            // R-4: the runtime item-name census at this journey's
            // representative state (the reading view, diagrams pending).
            AssertItemNamesAreSpeakable(process, "reading-diagram-lines");

            WaitUntilBothDiagramsPend(window, left);
            var failures = new List<string>();
            AutomationElement surface = WaitForElement(window, "ReadingSurface", left(TimeSpan.FromSeconds(10)));
            FlaUI.Core.Patterns.ITextPattern text = surface.Patterns.Text.Pattern;
            foreach (AutomationElement pending in DiagramsIn(window).Where(diagram => diagram.Name == DiagramLinesPending))
            {
                string line = EnclosingLineOf(text, pending);
                if (line != DiagramLinesPending)
                {
                    failures.Add($"a pending diagram's Line reads \"{line}\" (attempt 1)");
                }
            }
            Assert.True(
                DiagramsIn(window).Count(diagram => diagram.Name == DiagramLinesPending) == 2,
                "a diagram landed before its pending Line was read: raise the stage delay");

            // #2091: the flowchart lands in the rendered shape, or the landing
            // is recorded. #2153: only a landing a time budget stopped is tried
            // once more in a fresh process.
            (string Header, string Reason, int? Panics)? retried = null;
            try
            {
                if (DiagramLinesLandingFailure(window, left) is { } first)
                {
                    // #2153: the app ends before its panics are counted. A
                    // render abandoned at its budget runs on and can still
                    // panic (diagram.rs), and its line belongs in the count,
                    // so the count waits for a seen exit. The fact's finally
                    // never ends this process a second time.
                    Process ending = process;
                    process = null;
                    DiagramLinesAppEnd firstEnd = EndDiagramLinesApp(ending);
                    int? firstPanics = firstEnd.Exited ? RenderPanicsIn(DiagramLinesLog(testRoot, 1), firstEnd.Stderr) : null;
                    KeepDiagramLinesStderr(testRoot, 1, firstEnd.Stderr);
                    PreserveEvidence(Path.Combine(evidence, "attempt-1"), Path.GetDirectoryName(DiagramLinesLog(testRoot, 1))!);
                    string[] refusals = DiagramLinesRelaunchRefusals(first.Header, first.Reason, firstPanics, firstEnd.Exited);
                    if (refusals.Length > 0)
                    {
                        throw DiagramLinesMayNotRelaunch(first, firstPanics, refusals);
                    }
                    TimeSpan remaining = left(DiagramLinesBudget);
                    if (remaining < DiagramLinesRetryNeeds)
                    {
                        throw DiagramLinesPremise(
                            $"no retry: {remaining.TotalSeconds:0} s of the fact's {DiagramLinesBudget.TotalSeconds:0} s remained",
                            (1, first.Header, first.Reason, firstPanics, null));
                    }
                    NoteDiagramLinesRetry(
                        $"{evidence}: attempt 1 landed failed: \"{first.Header}\" / \"{first.Reason}\"; render-thread panics "
                        + $"in its app log and stderr: {DiagramLinesCount(firstPanics)}; relaunching {spent.Elapsed.TotalSeconds:0} s into the fact");
                    retried = (first.Header, first.Reason, firstPanics);
                    attempt = 2;
                    process = LaunchDiagramLines(DiagramLinesAttempt(testRoot, attempt));
                    window = OpenDiagramLinesInReading(process, automation, DiagramLinesAttempt(testRoot, attempt), left);
                    WaitUntilBothDiagramsPend(window, left);
                    if (DiagramLinesLandingFailure(window, left) is { } second)
                    {
                        // Attempt 2's count is taken the same way: its app
                        // ends first, and the count waits for a seen exit.
                        ending = process;
                        process = null;
                        DiagramLinesAppEnd secondEnd = EndDiagramLinesApp(ending);
                        int? secondPanics = secondEnd.Exited ? RenderPanicsIn(DiagramLinesLog(testRoot, 2), secondEnd.Stderr) : null;
                        KeepDiagramLinesStderr(testRoot, 2, secondEnd.Stderr);
                        throw DiagramLinesPremise(
                            secondEnd.Exited ? "retried once" : "retried once; attempt 2's app did not exit, so its render-thread panics are unread",
                            (1, first.Header, first.Reason, firstPanics, null),
                            (2, second.Header, second.Reason, secondPanics, second.Paragraph));
                    }
                }

                surface = WaitForElement(window, "ReadingSurface", left(TimeSpan.FromSeconds(10)));
                text = surface.Patterns.Text.Pattern;
                AutomationElement rendered = DiagramsIn(window).Single(diagram => diagram.Name == DiagramLinesFlowchart);
                AutomationElement failed = DiagramsIn(window).Single(diagram => diagram.Name.StartsWith("Mermaid diagram, source:", StringComparison.Ordinal));
                string renderedLine = EnclosingLineOf(text, rendered);
                if (renderedLine != DiagramLinesFlowchart)
                {
                    failures.Add($"the rendered diagram's Line reads \"{renderedLine}\" (attempt {attempt})");
                }
                string failedLine = EnclosingLineOf(text, failed);
                if (failedLine != "stuff")
                {
                    failures.Add($"the failed diagram's Line reads \"{failedLine}\" (attempt {attempt})");
                }
                string document = text.DocumentRange.GetText(-1);
                if (document.Contains(DiagramLinesPending, StringComparison.Ordinal))
                {
                    failures.Add($"the landed document still holds \"Diagram, rendering\" (attempt {attempt})");
                }

                Assert.True(failures.Count == 0, string.Join("\n", failures));
            }
            catch (Exception exception) when (retried is { } one && exception is not DiagramLinesPremiseException)
            {
                // #2091: a failure after the relaunch says the first launch
                // landed failed, and that this one came from the second.
                throw new Xunit.Sdk.XunitException(
                    $"attempt 1 landed failed: \"{one.Header}\" / \"{one.Reason}\" (render-thread panics in its app log and stderr: "
                    + $"{DiagramLinesCount(one.Panics)}); attempt 2: {exception.Message}",
                    exception);
            }
        }
        catch (Exception)
        {
            // #2091: the failing attempt's app logs outlive the folder the
            // finally deletes.
            PreserveEvidence(Path.Combine(evidence, $"attempt-{attempt}"), Path.GetDirectoryName(DiagramLinesLog(testRoot, attempt))!);
            throw;
        }
        finally
        {
            if (process is not null)
            {
                // The teardown's close: what it saw is not needed, and it
                // throws none of the failures it can meet, so the fact's own
                // exception stands.
                _ = EndDiagramLinesApp(process);
            }
            try
            {
                Directory.Delete(testRoot, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>#2091: the folder of one attempt of the diagram Line fact: its
    /// vault and its logs.</summary>
    private static string DiagramLinesAttempt(string testRoot, int attempt) => Path.Combine(testRoot, $"attempt-{attempt}");

    /// <summary>#2091: the app log of one attempt of the diagram Line fact.</summary>
    private static string DiagramLinesLog(string testRoot, int attempt) =>
        Path.Combine(DiagramLinesAttempt(testRoot, attempt), "logs", "slate-windows.log");

    /// <summary>#2091: writes the diagram Line fact's vault under
    /// <paramref name="attemptRoot"/> and starts Slate on it, with the
    /// attempt's own log folder and single-instance identity.</summary>
    private static Process LaunchDiagramLines(string attemptRoot)
    {
        string vaultRoot = Path.Combine(attemptRoot, "Diagram Lines Vault");
        Directory.CreateDirectory(vaultRoot);
        File.WriteAllText(Path.Combine(vaultRoot, "note.md"), DiagramLinesNote);
        var startInfo = new ProcessStartInfo(SlateWindowsExe())
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        ShellLaunch.ApplyDeviceState(startInfo);
        startInfo.ArgumentList.Add(vaultRoot);
        startInfo.Environment["SLATE_CENSUS_INSTANCE_ID"] = $"slate-reading-diagram-lines-{Guid.NewGuid():N}";
        startInfo.Environment["SLATE_LOG_DIR"] = Path.Combine(attemptRoot, "logs");
        // The census-gated seam holds the diagram stage, so the journey
        // reads the pending Lines before the diagrams land.
        startInfo.Environment["SLATE_TEST_DIAGRAM_STAGE_DELAY_MS"] = "15000";
        return Process.Start(startInfo)
            ?? throw new Xunit.Sdk.XunitException("SlateWindows.exe did not start.");
    }

    /// <summary>#2091: opens <c>note.md</c> from the files tree and switches it
    /// to the reading view. Its waits take their bounds from
    /// <paramref name="left"/>, except two: <c>WaitForTreeItemStartingWith</c>
    /// waits a fixed 10 s for the tree row, and <c>WaitForMenuItem</c> spends the
    /// one bound it is handed on three waits in a row.</summary>
    private static Window OpenDiagramLinesInReading(
        Process process, UIA3Automation automation, string attemptRoot, Func<TimeSpan, TimeSpan> left)
    {
        Window window = WaitForMainWindow(
            process, automation, Path.Combine(attemptRoot, "logs", "slate-windows.log"), left(TimeSpan.FromSeconds(30)));
        AutomationElement filesTree = WaitForElement(window, "FilesTree", left(TimeSpan.FromSeconds(30)));
        WaitForTreeItemStartingWith(filesTree, automation, "note.md").Patterns.SelectionItem.Pattern.Select();
        WaitForEditor(window, automation, "note.md editor", left(TimeSpan.FromSeconds(10)));
        WaitForMenuItem(window, "EditorMenu", "EditorToggleReadingModeMenuItem", left(TimeSpan.FromSeconds(10)))
            .Patterns.Invoke.Pattern.Invoke();
        _ = WaitForElement(window, "ReadingSurface", left(TimeSpan.FromSeconds(10)));
        return window;
    }

    private static AutomationElement[] DiagramsIn(Window window) =>
        window.FindAllDescendants(cf => cf.ByLocalizedControlType("diagram"));

    /// <summary>#2091: waits until both diagrams are pending: the stage seam
    /// holds them, so this is the state before either lands. A transient UI
    /// Automation fault counts as not pending yet.</summary>
    private static void WaitUntilBothDiagramsPend(Window window, Func<TimeSpan, TimeSpan> left)
    {
        bool pending = SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    return DiagramsIn(window).Count(diagram => diagram.Name == DiagramLinesPending) == 2;
                }
                catch (Exception exception) when (IsTransientUiaFault(exception))
                {
                    return false;
                }
            },
            left(TimeSpan.FromSeconds(30)));
        if (!pending)
        {
            throw new Xunit.Sdk.XunitException("the two diagrams were never pending together: " + DiagramLinesNamesOf(window));
        }
    }

    /// <summary>#2091: the diagrams' names for a failure message, read once
    /// and best effort: a transient fault in this read never replaces the
    /// failure it describes.</summary>
    private static string DiagramLinesNamesOf(Window window)
    {
        try
        {
            return string.Join(" | ", DiagramsIn(window).Select(diagram => diagram.Name));
        }
        catch (Exception exception) when (IsTransientUiaFault(exception))
        {
            return $"<unread: {exception.GetType().Name}>";
        }
    }

    /// <summary>
    /// #2091: waits until the diagrams land, then tells how the flowchart
    /// landed. A rendered flowchart's paragraph holds only its description,
    /// in range before the element. A failed one is named the same, and its
    /// paragraph holds the failure's header, its reason and the source before
    /// a zero-size element (<c>ReadingDocumentBuilder.ApplyFailureShape</c>).
    /// So the flowchart rendered when its enclosing paragraph, its ends
    /// trimmed, is its description exactly. Null then; otherwise that
    /// paragraph, and its first two lines, the header and the reason.
    /// </summary>
    /// <remarks>
    /// The landing wait's 90 s bound is the sum of the stage's 15 s hold,
    /// core's 20 s budget for a note's diagrams, the app's 5 s SVG decode and
    /// the projection, with margin. A cancelled stage starts its 15 s hold
    /// again when it runs again (<c>ReadingContentViewModel.RunDiagramStage</c>).
    /// Each spin reads the diagrams once, and a transient UI Automation fault
    /// counts as not landed yet. The paragraph is then read the same way: the
    /// surface, the flowchart and its paragraph in one try, within what is left
    /// of 10 s. A transient fault, or no element named for the flowchart (a
    /// busy or display-budget outcome stages it again,
    /// <c>ReadingContentViewModel</c>), means not read yet, and running out of
    /// time names the diagrams.
    /// </remarks>
    private static (string Paragraph, string Header, string Reason)? DiagramLinesLandingFailure(Window window, Func<TimeSpan, TimeSpan> left)
    {
        bool landed = SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    AutomationElement[] diagrams = DiagramsIn(window);
                    return diagrams.Any(diagram => diagram.Name == DiagramLinesFlowchart)
                        && !diagrams.Any(diagram => diagram.Name == DiagramLinesPending);
                }
                catch (Exception exception) when (IsTransientUiaFault(exception))
                {
                    return false;
                }
            },
            left(TimeSpan.FromSeconds(90)));
        if (!landed)
        {
            throw new Xunit.Sdk.XunitException("the diagrams never landed: " + DiagramLinesNamesOf(window));
        }
        string? paragraph = null;
        bool read = SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    AutomationElement? surface = window.FindFirstDescendant(condition => condition.ByAutomationId("ReadingSurface"));
                    AutomationElement? flowchart = DiagramsIn(window).FirstOrDefault(diagram => diagram.Name == DiagramLinesFlowchart);
                    if (surface is null || flowchart is null)
                    {
                        return false;
                    }
                    paragraph = EnclosingParagraphOf(surface.Patterns.Text.Pattern, flowchart);
                    return true;
                }
                catch (Exception exception) when (IsTransientUiaFault(exception))
                {
                    return false;
                }
            },
            left(TimeSpan.FromSeconds(10)));
        if (!read || paragraph is null)
        {
            throw new Xunit.Sdk.XunitException("the landed flowchart's paragraph could not be read: " + DiagramLinesNamesOf(window));
        }
        if (paragraph == DiagramLinesFlowchart)
        {
            return null;
        }
        string[] lines = paragraph.Split(DiagramLinesBreaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (paragraph, lines.Length > 0 ? lines[0] : string.Empty, lines.Length > 1 ? lines[1] : string.Empty);
    }

    /// <summary>#2153: why a failed landing may not be relaunched, a clause for
    /// each condition it fails. Only a time budget can stop one render and
    /// spare the next, so a relaunch may clear a landing only when its header
    /// is a failed render's, its reason is one of the budget sentences, and
    /// the attempt's app was seen to exit and its app log and stderr were read
    /// and hold no render-thread panic. None when all three hold.</summary>
    private static string[] DiagramLinesRelaunchRefusals(string header, string reason, int? panics, bool exited)
    {
        var refusals = new List<string>();
        if (header != DiagramLinesFailedHeader)
        {
            refusals.Add($"its header is not \"{DiagramLinesFailedHeader}\"");
        }
        if (!DiagramLinesRenderBudgetReasons().Contains(reason) && !DiagramLinesDecodeBudgetReasons().Contains(reason))
        {
            refusals.Add("its reason is not a time budget's sentence");
        }
        if (!exited)
        {
            refusals.Add("its app did not exit, so its render-thread panics are unread");
        }
        else if (panics is not { } count)
        {
            refusals.Add("its render-thread panics are unread");
        }
        else if (count > 0)
        {
            refusals.Add($"its app log and stderr hold {count} render-thread {(count == 1 ? "panic" : "panics")}");
        }
        return [.. refusals];
    }

    /// <summary>#2153: the premise failure for a failed landing that may not be
    /// relaunched, at attempt 1, naming the conditions it failed, what the
    /// paragraph read, its header, its reason and the panic count.</summary>
    private static DiagramLinesPremiseException DiagramLinesMayNotRelaunch(
        (string Paragraph, string Header, string Reason) landing, int? panics, string[] refusals) =>
        new("premise: the flowchart's landing may not be relaunched (attempt 1): " + string.Join(", ", refusals)
            + $"; its paragraph reads \"{DiagramLinesQuote(landing.Paragraph)}\"; header \"{DiagramLinesShown(landing.Header)}\" / "
            + $"reason \"{DiagramLinesShown(landing.Reason)}\" (render-thread panics in its app log and stderr: {DiagramLinesCount(panics)}); "
            + "a relaunch follows only a time budget's sentence under the failed render's header, with no render-thread panic");

    /// <summary>#2153: text from a text range for a failure message, with an
    /// embedded element shown as [object].</summary>
    private static string DiagramLinesShown(string text) =>
        text.Replace(DiagramLinesObject, "[object]", StringComparison.Ordinal);

    /// <summary>#2153: a paragraph on one line for a failure message: its lines
    /// joined by " | ", an embedded element shown as [object], and the whole
    /// cut to its first 240 characters with its length named.</summary>
    private static string DiagramLinesQuote(string paragraph)
    {
        string oneLine = string.Join(
            " | ",
            DiagramLinesShown(paragraph)
                .Split(DiagramLinesBreaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return oneLine.Length <= DiagramLinesQuotedParagraph
            ? oneLine
            : $"{oneLine[..DiagramLinesQuotedParagraph]}... ({oneLine.Length} characters in all)";
    }

    /// <summary>#2091: the premise failure for a flowchart that landed failed,
    /// naming each attempt's header and reason, how many times its app log and
    /// stderr say the render thread panicked, and the sum over every launch. A
    /// count that could not be taken is "unread", and so is the sum. #2153: a
    /// landing given its paragraph quotes it, as attempt 1's refusal
    /// does.</summary>
    private static DiagramLinesPremiseException DiagramLinesPremise(
        string retry, params (int Attempt, string Header, string Reason, int? Panics, string? Paragraph)[] landings) =>
        new("premise: the flowchart's render failed "
            + string.Join(
                "; ",
                landings.Select(landing =>
                    $"(attempt {landing.Attempt}): \"{DiagramLinesShown(landing.Header)}\" / \"{DiagramLinesShown(landing.Reason)}\" "
                    + $"(render-thread panics in its app log and stderr: {DiagramLinesCount(landing.Panics)})"
                    + (landing.Paragraph is { } paragraph ? $", its paragraph reading \"{DiagramLinesQuote(paragraph)}\"" : string.Empty)))
            + $"; {retry}; render-thread panics over {landings.Length} launch(es): "
            + DiagramLinesCount(landings.Any(landing => landing.Panics is null) ? null : landings.Sum(landing => landing.Panics)));

    /// <summary>#2091: a panic count as the messages print it.</summary>
    private static string DiagramLinesCount(int? count) =>
        count is { } known ? known.ToString(System.Globalization.CultureInfo.InvariantCulture) : "unread";

    /// <summary>#2091: the premise failure. A failure after the relaunch is
    /// rethrown naming attempt 1, except this one, which names both attempts
    /// itself.</summary>
    private sealed class DiagramLinesPremiseException(string message) : Xunit.Sdk.XunitException(message);

    /// <summary>#2091: the paragraph that encloses an embedded element's own
    /// range, cross-process, with whitespace and U+FFFC trimmed from its
    /// ends.</summary>
    private static string EnclosingParagraphOf(FlaUI.Core.Patterns.ITextPattern text, AutomationElement element)
    {
        FlaUI.Core.ITextRange range = text.RangeFromChild(element);
        range.ExpandToEnclosingUnit(TextUnit.Paragraph);
        return (range.GetText(-1) ?? string.Empty).Trim(DiagramLinesParagraphEnds);
    }

    /// <summary>#2091 (R3): how many times an exited app says core's diagram
    /// render thread panicked. Core catches a render's panic (#1631) after
    /// Rust's default hook has written it to stderr, which the app sends to
    /// its log (<c>HostLog.RedirectNativeStderrToAppLog</c>). #2153: when that
    /// redirect fails, native stderr, panic lines included, goes to the pipe
    /// <see cref="LaunchDiagramLines"/> redirects. When Windows refuses the
    /// redirect, the log gets a <c>NativeStderrRedirectFailed</c> line; when
    /// the log cannot be opened, nothing is written. So the lines of the log
    /// and of <paramref name="stderr"/>, the pipe's text, are counted
    /// together. Each native write goes to one of the two, so no line is
    /// counted twice. An empty log is a read log: a genuine
    /// budget failure need not write to it. The log is read once, through
    /// <see cref="GateFile"/>, trying a refused open again for
    /// <see cref="DiagramLinesLogPatience"/>. Null when the log is absent or
    /// still refused, or when the stderr was not read.</summary>
    private static int? RenderPanicsIn(string logFile, string? stderr)
    {
        if (stderr is null)
        {
            return null;
        }
        string log;
        try
        {
            log = GateFile.ReadText(logFile, DiagramLinesLogPatience, refused: null);
        }
        catch (IOException)
        {
            return null;
        }
        return DiagramLinesPanicLines(log) + DiagramLinesPanicLines(stderr);
    }

    /// <summary>#2091: the render-thread panic lines in a text.</summary>
    private static int DiagramLinesPanicLines(string text) =>
        text.Split('\n').Count(line =>
            line.Contains("'slate-diagram-render'", StringComparison.Ordinal)
            && line.Contains(" panicked at ", StringComparison.Ordinal));

    /// <summary>#2153: keeps an attempt's stderr text beside its app log as
    /// <c>stderr.txt</c>, so the evidence holds every panic line the count
    /// saw. Nothing is written for an empty or unread stderr. Best
    /// effort.</summary>
    private static void KeepDiagramLinesStderr(string testRoot, int attempt, string? stderr)
    {
        if (string.IsNullOrEmpty(stderr))
        {
            return;
        }

        try
        {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(DiagramLinesLog(testRoot, attempt))!, "stderr.txt"), stderr);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>#2091 (R6): a line about a retried landing, for the test
    /// output (as <c>SkipStolenChordLeg</c> writes its line) and for the run's
    /// evidence (as <c>NoteSettle</c> keeps its lines). Best effort.</summary>
    private static void NoteDiagramLinesRetry(string line)
    {
        Console.WriteLine($"[accessibility] {line}");
        string? directory = Environment.GetEnvironmentVariable("SLATE_ACCESSIBILITY_EVIDENCE_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "diagram-line-retries.log"), line + "\n");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>#2153: how an app's close ended: whether the process was seen
    /// to exit, and the text of its redirected stderr, or null when it was
    /// not read (no exit seen, or the read did not end in time).</summary>
    private readonly record struct DiagramLinesAppEnd(bool Exited, string? Stderr);

    /// <summary>#2091: closes Slate as the fact's teardown always has, bounded:
    /// WM_CLOSE, then a kill of its tree after 5 s. The close and the kill are
    /// best effort, since the process can exit between any two of these calls,
    /// and the process is disposed whatever happens, once. #2153: says whether
    /// the process was seen to exit (a throw while asking counts as no) and,
    /// when it was, reads its stderr first (<see cref="DiagramLinesStderrOf"/>).
    /// Its stdout is redirected too and stays unread, as before: Rust's panic
    /// hook writes to stderr only. It throws none of the failures it can
    /// meet.</summary>
    private static DiagramLinesAppEnd EndDiagramLinesApp(Process process)
    {
        try
        {
            try
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    if (!process.WaitForExit(5_000))
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(5_000);
                    }
                }
            }
            catch (Exception exception) when (
                exception is AggregateException or System.ComponentModel.Win32Exception or InvalidOperationException
                    or NotSupportedException)
            {
                // Best effort: whether it exited is asked next.
            }

            bool exited;
            try
            {
                exited = process.HasExited;
            }
            catch (Exception exception) when (
                exception is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
            {
                exited = false;
            }
            return new DiagramLinesAppEnd(exited, exited ? DiagramLinesStderrOf(process) : null);
        }
        finally
        {
            process.Dispose();
        }
    }

    /// <summary>#2153: an exited app's redirected stderr, read to its end
    /// within <see cref="DiagramLinesStderrPatience"/>; null when the read
    /// fails or does not end in time.</summary>
    private static string? DiagramLinesStderrOf(Process process)
    {
        try
        {
            using var stop = new CancellationTokenSource();
            Task<string> read = process.StandardError.ReadToEndAsync(stop.Token);
            if (read.Wait(DiagramLinesStderrPatience))
            {
                return read.Result;
            }
            stop.Cancel();
            return null;
        }
        catch (Exception exception) when (
            exception is AggregateException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>#1708: the Line that encloses an embedded element's own range,
    /// cross-process, as NVDA reads it on reaching the element: its words, with
    /// the object's space, U+FFFC and the break trimmed.</summary>
    private static string EnclosingLineOf(FlaUI.Core.Patterns.ITextPattern text, AutomationElement element)
    {
        FlaUI.Core.ITextRange range = text.RangeFromChild(element);
        range.ExpandToEnclosingUnit(TextUnit.Line);
        return (range.GetText(-1) ?? string.Empty).Trim(' ', '\uFFFC', '\r', '\n');
    }

    /// <summary>#1708, for the RangeFromChild census: a math or diagram
    /// element's enclosing Line reads its name, or the failure says what it
    /// reads.</summary>
    private static string? LineReadsTheName(FlaUI.Core.Patterns.ITextPattern text, string kind, AutomationElement element)
    {
        try
        {
            string name = element.Properties.Name.ValueOrDefault ?? string.Empty;
            string line = EnclosingLineOf(text, element);
            return name.Length > 0 && line.Contains(name, StringComparison.Ordinal)
                ? null
                : $"{kind}: its enclosing Line reads \"{line}\", not its name \"{name}\"";
        }
        catch (Exception exception)
        {
            // Collected like ProbeRangeFromChild's failures, so the census
            // reports every kind.
            return $"{kind}: its enclosing Line: {exception.GetType().Name}: {exception.Message}";
        }
    }
}
