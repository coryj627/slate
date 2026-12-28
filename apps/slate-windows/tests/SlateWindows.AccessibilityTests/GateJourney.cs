// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SlateWindows.AccessibilityTests;

/// <summary>
/// #1955: the one seam every shell-gate journey launches, runs and tears
/// down through. The journey launches the app and drives it; the teardown
/// ends the app and deletes the journey's folders. When the journey fails,
/// its app log is copied out before the teardown runs, into
/// <c>SLATE_ACCESSIBILITY_EVIDENCE_DIR\&lt;name&gt;</c> (the folder the lane
/// uploads), and the test output names the kept log. When it passes, nothing
/// is kept and the teardown cleans up as before. A skip is no failure.
/// </summary>
/// <remarks>
/// <para>
/// Both delegates run on the calling thread, one after the other: the
/// journey, then (whatever the journey did) the teardown. The unit
/// project's <c>ShellLaunchCensus</c> fails any launch of the app that does
/// not run inside a journey handed to this seam.
/// </para>
/// <para>
/// With the variable unset (a run on a developer's desktop) the log is kept
/// under <c>%TEMP%\slate-accessibility-evidence</c>, so a local failure keeps
/// it too, in place of what an earlier run kept under the same name. The copy
/// is best effort: an error while keeping never replaces the journey's own
/// failure.
/// </para>
/// </remarks>
internal static class GateJourney
{
    internal const string EvidenceVariable = "SLATE_ACCESSIBILITY_EVIDENCE_DIR";

    internal const string AppLog = "slate-windows.log";

    /// <summary>Runs a journey whose app writes its log to
    /// <paramref name="logDirectory"/>, kept as <paramref name="name"/>.</summary>
    internal static void Run(string name, string logDirectory, Action journey, Action teardown) =>
        RunKeeping(EvidenceRoot(), () => [(name, logDirectory)], journey, teardown, Say);

    /// <summary>Runs a journey that launches the app more than once, each
    /// launch with a log directory of its own.</summary>
    internal static void Run((string Name, string LogDirectory)[] evidence, Action journey, Action teardown) =>
        RunKeeping(EvidenceRoot(), () => evidence, journey, teardown, Say);

    /// <summary>Runs a journey whose log directory, or its name, is known only
    /// once it has run: <paramref name="evidence"/> is read when the journey
    /// fails.</summary>
    internal static void Run(Func<(string Name, string LogDirectory)> evidence, Action journey, Action teardown) =>
        RunKeeping(EvidenceRoot(), () => [evidence()], journey, teardown, Say);

    /// <summary>The seam itself, with where it keeps and what it says handed
    /// in, so its own facts run it without the app.</summary>
    internal static void RunKeeping(
        string evidenceRoot,
        Func<IReadOnlyList<(string Name, string LogDirectory)>> evidence,
        Action journey,
        Action teardown,
        Action<string> say)
    {
        // A line that cannot be said is dropped: it never replaces the
        // journey's failure, nor keeps the next entry from being kept.
        void Tell(string line)
        {
            try
            {
                say(line);
            }
            catch (Exception)
            {
            }
        }

        try
        {
            journey();
        }
        catch (Exception failure) when (failure is not Xunit.Sdk.SkipException)
        {
            KeepAll(evidenceRoot, evidence, Tell);
            throw;
        }
        finally
        {
            teardown();
        }
    }

    /// <summary>The folder the kept logs go under.</summary>
    internal static string EvidenceRoot() =>
        Environment.GetEnvironmentVariable(EvidenceVariable) is { } set && !string.IsNullOrWhiteSpace(set)
            ? set
            : LocalEvidenceRoot();

    /// <summary>Where the logs are kept when the run names no folder: one
    /// folder per name, which every later run that fails under that name
    /// reuses.</summary>
    internal static string LocalEvidenceRoot() => Path.Combine(Path.GetTempPath(), "slate-accessibility-evidence");

    /// <summary>
    /// Copies every file of <paramref name="logDirectory"/> into
    /// <paramref name="evidenceRoot"/><c>\</c><paramref name="name"/> and
    /// returns where the app log now is, or <c>null</c> when there was
    /// nothing to keep. The app holds its log open for writing, so each file
    /// is read through <see cref="GateFile"/>, which shares it with the
    /// writer; a file that cannot be read is skipped. Every file is read
    /// before anything under the name is touched, so a keep that finds its
    /// source gone, or reads nothing, leaves the log already kept there. Under
    /// <see cref="LocalEvidenceRoot"/> the folder's own files from an earlier
    /// run are then deleted, so what is kept is this run's alone; a folder
    /// within it, another name's, is left. A run's own folder (the lane's) is
    /// new for each job, so nothing there is deleted. Two local runs of one
    /// journey at once share its folder, and can leave a mix of their files:
    /// the desktop takes one run at a time.
    /// </summary>
    internal static string? Keep(string evidenceRoot, string name, string logDirectory)
    {
        if (string.IsNullOrWhiteSpace(logDirectory) || !Directory.Exists(logDirectory))
        {
            return null;
        }

        string destination = Path.Combine(evidenceRoot, name);
        var read = new List<(string Name, byte[] Bytes)>();
        foreach (string file in Directory.EnumerateFiles(logDirectory))
        {
            try
            {
                if (GateFile.TryReadBytes(file) is { } bytes)
                {
                    read.Add((Path.GetFileName(file), bytes));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Best effort: keep reading the rest.
            }
        }
        if (read.Count == 0)
        {
            return null;
        }

        Directory.CreateDirectory(destination);
        if (string.Equals(Path.GetFullPath(evidenceRoot), Path.GetFullPath(LocalEvidenceRoot()), StringComparison.OrdinalIgnoreCase))
        {
            foreach (string stale in Directory.EnumerateFiles(destination))
            {
                try
                {
                    File.Delete(stale);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Best effort: the copy below writes over what it can.
                }
            }
        }
        foreach ((string file, byte[] bytes) in read)
        {
            try
            {
                File.WriteAllBytes(Path.Combine(destination, file), bytes);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Best effort: keep copying the rest.
            }
        }

        string log = Path.Combine(destination, AppLog);
        return File.Exists(log) ? log : destination;
    }

    private static void KeepAll(
        string evidenceRoot, Func<IReadOnlyList<(string Name, string LogDirectory)>> evidence, Action<string> say)
    {
        try
        {
            foreach ((string name, string logDirectory) in evidence())
            {
                try
                {
                    say(Keep(evidenceRoot, name, logDirectory) is { } kept
                        ? $"The failing journey's app log is kept at {kept}"
                        : $"The failing journey {name} left no app log to keep (looked in {logDirectory})");
                }
                catch (Exception exception)
                {
                    // Any fault, so one entry that cannot be kept never ends
                    // the loop before the next.
                    say($"The failing journey {name}'s app log could not be kept: {exception.Message}");
                }
            }
        }
        catch (Exception exception)
        {
            // Best effort: the journey's own failure is what the run reports.
            say($"The failing journey's app log could not be kept: {exception.Message}");
        }
    }

    /// <summary>Writes to the running test's output; outside a test there is
    /// no output to write to, and the line is dropped.</summary>
    private static void Say(string line)
    {
        try
        {
            TestContext.Current.TestOutputHelper?.WriteLine(line);
        }
        catch (InvalidOperationException)
        {
        }
    }
}
