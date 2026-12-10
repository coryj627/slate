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
    /// Most of its waits are bounded by what is left of this. Four are not:
    /// the files tree row waits a fixed 10 s, <c>AssertItemNamesAreSpeakable</c>
    /// a fixed 15 s, <c>EndDiagramLinesApp</c> up to 10 s, and
    /// <c>WaitForMenuItem</c> spends the one bound it is handed on three waits
    /// in a row. So past the 210 s mark the fact can still spend the menu's two
    /// extra waits (20 s), a tree row (10 s) and the teardown's close (10 s).
    /// The speakable census runs once, early in the first launch. With the
    /// evidence copies that is about 250 to 260 s in all, plus the time UI
    /// Automation calls take, which nothing here bounds. That stays inside the
    /// shell gate's 5-minute hang timer (windows.yml,
    /// <c>--blame-hang-timeout 5m</c>).</summary>
    private static readonly TimeSpan DiagramLinesBudget = TimeSpan.FromSeconds(210);

    /// <summary>#2091: the least of the budget a relaunch is started with: a
    /// launch, the open, the stage's 15 s hold and a landing.</summary>
    private static readonly TimeSpan DiagramLinesRetryNeeds = TimeSpan.FromSeconds(60);

    /// <summary>What may stand at a paragraph's ends besides its words:
    /// whitespace, its break and an embedded element's U+FFFC.</summary>
    private static readonly char[] DiagramLinesParagraphEnds = [' ', '\t', '\r', '\n', '\u00A0', '\uFFFC'];

    private static readonly char[] DiagramLinesBreaks = ['\r', '\n'];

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
    /// enclosing paragraph reads its description and nothing more. A failed
    /// landing, such as a render past core's 5 s budget on a slow runner, keeps
    /// the attempt's app logs in the evidence and adds a line to
    /// <c>diagram-line-retries.log</c> there and to the test output. It is
    /// tried once more, in a fresh process on a fresh copy of the vault, only
    /// if at least 60 s of the budget remain; otherwise the premise fails at
    /// attempt 1. A fresh process remembers no earlier render or decode, and a
    /// fresh vault has no saved workspace to reopen the note in reading mode.
    /// A second failed landing fails the premise, naming both attempts' header
    /// and reason. Any other failure after the relaunch names attempt 1's
    /// header and reason, then attempt 2's own message.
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
            // is recorded and tried once more in a fresh process.
            (string Header, string Reason, int? Panics)? retried = null;
            try
            {
                if (DiagramLinesLandingFailure(window, left) is { } first)
                {
                    int? firstPanics = RenderPanicsIn(DiagramLinesLog(testRoot, 1));
                    PreserveEvidence(Path.Combine(evidence, "attempt-1"), Path.GetDirectoryName(DiagramLinesLog(testRoot, 1))!);
                    TimeSpan remaining = left(DiagramLinesBudget);
                    if (remaining < DiagramLinesRetryNeeds)
                    {
                        throw DiagramLinesPremise(
                            $"no retry: {remaining.TotalSeconds:0} s of the fact's {DiagramLinesBudget.TotalSeconds:0} s remained",
                            (1, first.Header, first.Reason, firstPanics));
                    }
                    NoteDiagramLinesRetry(
                        $"{evidence}: attempt 1 landed failed: \"{first.Header}\" / \"{first.Reason}\"; render-thread panics "
                        + $"in its app log: {DiagramLinesCount(firstPanics)}; relaunching {spent.Elapsed.TotalSeconds:0} s into the fact");
                    retried = (first.Header, first.Reason, firstPanics);
                    // The fact's finally never ends this process a second
                    // time, even if ending it throws.
                    Process ending = process;
                    process = null;
                    EndDiagramLinesApp(ending);
                    attempt = 2;
                    process = LaunchDiagramLines(DiagramLinesAttempt(testRoot, attempt));
                    window = OpenDiagramLinesInReading(process, automation, DiagramLinesAttempt(testRoot, attempt), left);
                    WaitUntilBothDiagramsPend(window, left);
                    if (DiagramLinesLandingFailure(window, left) is { } second)
                    {
                        throw DiagramLinesPremise(
                            "retried once",
                            (1, first.Header, first.Reason, firstPanics),
                            (2, second.Header, second.Reason, RenderPanicsIn(DiagramLinesLog(testRoot, 2))));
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
                    $"attempt 1 landed failed: \"{one.Header}\" / \"{one.Reason}\" (render-thread panics in its app log: "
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
                EndDiagramLinesApp(process);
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
    /// holds them, so this is the state before either lands.</summary>
    private static void WaitUntilBothDiagramsPend(Window window, Func<TimeSpan, TimeSpan> left) =>
        Assert.True(
            SpinWait.SpinUntil(
                () => DiagramsIn(window).Count(diagram => diagram.Name == DiagramLinesPending) == 2,
                left(TimeSpan.FromSeconds(30))),
            "the two diagrams were never pending together: " + string.Join(" | ", DiagramsIn(window).Select(diagram => diagram.Name)));

    /// <summary>
    /// #2091: waits until the diagrams land, then tells how the flowchart
    /// landed. A rendered flowchart's paragraph holds only its description,
    /// in range before the element. A failed one is named the same, and its
    /// paragraph holds the failure's header, its reason and the source before
    /// a zero-size element (<c>ReadingDocumentBuilder.ApplyFailureShape</c>).
    /// So the flowchart rendered when its enclosing paragraph, its ends
    /// trimmed, is its description exactly. Null then; otherwise that
    /// paragraph's first two lines, the header and the reason.
    /// </summary>
    /// <remarks>
    /// The landing wait's 90 s bound is the sum of the stage's 15 s hold,
    /// core's 20 s budget for a note's diagrams, the app's 5 s SVG decode and
    /// the projection, with margin. A cancelled stage starts its 15 s hold
    /// again when it runs again (<c>ReadingContentViewModel.RunDiagramStage</c>).
    /// Each spin reads the diagrams once, and a transient UI Automation fault
    /// counts as not landed yet.
    /// </remarks>
    private static (string Header, string Reason)? DiagramLinesLandingFailure(Window window, Func<TimeSpan, TimeSpan> left)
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
            string names;
            try
            {
                names = string.Join(" | ", DiagramsIn(window).Select(diagram => diagram.Name));
            }
            catch (Exception exception) when (IsTransientUiaFault(exception))
            {
                names = $"<unread: {exception.GetType().Name}>";
            }
            throw new Xunit.Sdk.XunitException("the diagrams never landed: " + names);
        }
        AutomationElement surface = WaitForElement(window, "ReadingSurface", left(TimeSpan.FromSeconds(10)));
        AutomationElement flowchart = DiagramsIn(window).Single(diagram => diagram.Name == DiagramLinesFlowchart);
        string paragraph = EnclosingParagraphOf(surface.Patterns.Text.Pattern, flowchart);
        if (paragraph == DiagramLinesFlowchart)
        {
            return null;
        }
        string[] lines = paragraph.Split(DiagramLinesBreaks, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (lines.Length > 0 ? lines[0] : string.Empty, lines.Length > 1 ? lines[1] : string.Empty);
    }

    /// <summary>#2091: the premise failure for a flowchart that landed failed,
    /// naming each attempt's header and reason, how many times its app log says
    /// the render thread panicked, and the sum over every launch. A log that
    /// could not be read counts as "unread", and so does the sum.</summary>
    private static DiagramLinesPremiseException DiagramLinesPremise(
        string retry, params (int Attempt, string Header, string Reason, int? Panics)[] landings) =>
        new("premise: the flowchart's render failed "
            + string.Join(
                "; ",
                landings.Select(landing =>
                    $"(attempt {landing.Attempt}): \"{landing.Header}\" / \"{landing.Reason}\" "
                    + $"(render-thread panics in its app log: {DiagramLinesCount(landing.Panics)})"))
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

    /// <summary>#2091 (R3): how many times an app log says core's diagram
    /// render thread panicked. Core catches a render's panic (#1631) after
    /// Rust's default hook has written it to stderr, which the app sends to
    /// its log (<c>HostLog.RedirectNativeStderrToAppLog</c>). Read once,
    /// through <see cref="GateFile"/>. Null when the log could not be read.</summary>
    private static int? RenderPanicsIn(string logFile) =>
        GateFile.TryReadText(logFile) is { } log
            ? log.Split('\n').Count(line =>
                line.Contains("'slate-diagram-render'", StringComparison.Ordinal)
                && line.Contains(" panicked at ", StringComparison.Ordinal))
            : null;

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

    /// <summary>#2091: closes Slate as the fact's teardown always has, bounded:
    /// WM_CLOSE, then a kill of its tree after 5 s. The close and the kill are
    /// best effort, since the process can exit between any two of these calls,
    /// and the process is disposed whatever happens.</summary>
    private static void EndDiagramLinesApp(Process process)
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
            exception is AggregateException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Best effort: a process that exited or would not die leaves the
            // fact's own failure, if any, to speak.
        }
        finally
        {
            process.Dispose();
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
