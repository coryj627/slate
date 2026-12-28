// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SlateWindows.AccessibilityTests;

/// <summary>
/// #1955: what <see cref="GateJourney"/> does with a journey's app log. These
/// run without the app: the journey writes a log file the way the app does,
/// and the teardown deletes its folder the way every journey's does.
/// </summary>
public sealed class GateJourneyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "slate-gate-journey-" + Guid.NewGuid().ToString("N"));

    public GateJourneyTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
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

    private string Evidence => Path.Combine(_root, "evidence");

    private string Logs => Path.Combine(_root, "journey", "logs");

    private void WriteTheAppLog(string line)
    {
        Directory.CreateDirectory(Logs);
        File.WriteAllText(Path.Combine(Logs, GateJourney.AppLog), line);
    }

    private void TearDown() => Directory.Delete(Path.Combine(_root, "journey"), recursive: true);

    /// <summary>A failing journey's log is copied out under its name before
    /// the teardown deletes the folder, the test output names where, and the
    /// journey's own failure is what the run sees.</summary>
    [Fact]
    public void AFailingJourneyKeepsItsAppLogBeforeItsTeardownAndSaysWhere()
    {
        var said = new List<string>();
        var tornDown = false;

        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => GateJourney.RunKeeping(
            Evidence,
            () => [("A_Journey", Logs)],
            () =>
            {
                WriteTheAppLog("the app's last line\n");
                throw new InvalidOperationException("the journey's own failure");
            },
            () =>
            {
                TearDown();
                tornDown = true;
            },
            said.Add));

        Assert.Equal("the journey's own failure", failure.Message);
        Assert.True(tornDown, "the teardown did not run after the failure");
        Assert.False(Directory.Exists(Logs), "the teardown did not delete the journey's folder");
        string kept = Path.Combine(Evidence, "A_Journey", GateJourney.AppLog);
        Assert.Equal("the app's last line\n", GateFile.ReadText(kept));
        Assert.Contains(said, line => line.Contains(kept, StringComparison.Ordinal));
    }

    /// <summary>A journey that passes keeps nothing, and its teardown cleans
    /// up as before.</summary>
    [Fact]
    public void APassingJourneyKeepsNothingAndStillTearsDown()
    {
        var said = new List<string>();
        var tornDown = false;

        GateJourney.RunKeeping(
            Evidence,
            () => [("A_Journey", Logs)],
            () => WriteTheAppLog("the app's last line\n"),
            () =>
            {
                TearDown();
                tornDown = true;
            },
            said.Add);

        Assert.True(tornDown, "the teardown did not run after the journey passed");
        Assert.False(Directory.Exists(Logs), "the teardown did not delete the journey's folder");
        Assert.False(Directory.Exists(Evidence), "a passing journey kept evidence");
        Assert.Empty(said);
    }

    /// <summary>A journey with two launches keeps each launch's log under
    /// its own name, and the names are read when the journey fails, so a
    /// journey can name the launch it reached.</summary>
    [Fact]
    public void AFailingJourneyKeepsEachLaunchsLogUnderTheNameItReached()
    {
        var said = new List<string>();
        string second = Path.Combine(_root, "journey", "relaunch");
        int reached = 1;

        Assert.Throws<InvalidOperationException>(() => GateJourney.RunKeeping(
            Evidence,
            () => [($"A_Journey/attempt-{reached}", Logs), ("A_Journey/relaunch", second)],
            () =>
            {
                WriteTheAppLog("first\n");
                Directory.CreateDirectory(second);
                File.WriteAllText(Path.Combine(second, GateJourney.AppLog), "second\n");
                reached = 2;
                throw new InvalidOperationException("the relaunch failed");
            },
            TearDown,
            said.Add));

        Assert.Equal("first\n", GateFile.ReadText(Path.Combine(Evidence, "A_Journey", "attempt-2", GateJourney.AppLog)));
        Assert.Equal("second\n", GateFile.ReadText(Path.Combine(Evidence, "A_Journey", "relaunch", GateJourney.AppLog)));
        Assert.Equal(2, said.Count);
    }

    /// <summary>An entry that cannot be kept, of any fault, is said and the
    /// next entry is still kept.</summary>
    [Fact]
    public void AnEntryThatCannotBeKeptLeavesTheNextOneKept()
    {
        var said = new List<string>();

        Assert.Throws<InvalidOperationException>(() => GateJourney.RunKeeping(
            Evidence,
            () => [(null!, Logs), ("A_Journey", Logs)],
            () =>
            {
                WriteTheAppLog("the app's last line\n");
                throw new InvalidOperationException("the journey's own failure");
            },
            TearDown,
            said.Add));

        Assert.Contains(said, line => line.Contains("could not be kept", StringComparison.Ordinal));
        Assert.Equal("the app's last line\n", GateFile.ReadText(Path.Combine(Evidence, "A_Journey", GateJourney.AppLog)));
    }

    /// <summary>A line that cannot be said never replaces the journey's own
    /// failure, and never keeps the next entry from being kept.</summary>
    [Fact]
    public void ALineThatCannotBeSaidLeavesTheJourneysFailureAndTheNextEntryKept()
    {
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => GateJourney.RunKeeping(
            Evidence,
            () => [("A_Journey", Logs), ("A_Journey/relaunch", Logs)],
            () =>
            {
                WriteTheAppLog("the app's last line\n");
                throw new InvalidOperationException("the journey's own failure");
            },
            TearDown,
            _ => throw new FormatException("the line could not be said")));

        Assert.Equal("the journey's own failure", failure.Message);
        Assert.Equal("the app's last line\n", GateFile.ReadText(Path.Combine(Evidence, "A_Journey", GateJourney.AppLog)));
        Assert.Equal("the app's last line\n", GateFile.ReadText(Path.Combine(Evidence, "A_Journey", "relaunch", GateJourney.AppLog)));
    }

    /// <summary>A keep reads its files before it deletes what stands under
    /// the name, so one whose folder is already empty leaves the log kept
    /// there and says it kept nothing.</summary>
    [Fact]
    public void AKeepThatReadsNothingLeavesWhatStandsUnderItsName()
    {
        string name = "GateJourneyTests-" + Guid.NewGuid().ToString("N");
        string local = Path.Combine(GateJourney.LocalEvidenceRoot(), name);
        try
        {
            Directory.CreateDirectory(local);
            File.WriteAllText(Path.Combine(local, GateJourney.AppLog), "the kept line\n");
            Directory.CreateDirectory(Logs);

            Assert.Null(GateJourney.Keep(GateJourney.LocalEvidenceRoot(), name, Logs));

            Assert.Equal("the kept line\n", GateFile.ReadText(Path.Combine(local, GateJourney.AppLog)));
        }
        finally
        {
            try
            {
                Directory.Delete(local, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Under the local root, a later keep under a name replaces what
    /// an earlier run kept there, and leaves another name's folder within it;
    /// under a run's own root nothing already there is deleted.</summary>
    [Fact]
    public void AKeepUnderTheLocalRootReplacesAnEarlierRunsFiles()
    {
        string name = "GateJourneyTests-" + Guid.NewGuid().ToString("N");
        string local = Path.Combine(GateJourney.LocalEvidenceRoot(), name);
        try
        {
            Directory.CreateDirectory(Path.Combine(local, "relaunch"));
            File.WriteAllText(Path.Combine(local, "slate-windows.1.log"), "an earlier run\n");
            File.WriteAllText(Path.Combine(local, "relaunch", GateJourney.AppLog), "another name\n");
            Directory.CreateDirectory(Path.Combine(Evidence, name));
            File.WriteAllText(Path.Combine(Evidence, name, "slate-windows.1.log"), "this run\n");
            WriteTheAppLog("the app's last line\n");

            _ = GateJourney.Keep(GateJourney.LocalEvidenceRoot(), name, Logs);
            _ = GateJourney.Keep(Evidence, name, Logs);

            Assert.False(File.Exists(Path.Combine(local, "slate-windows.1.log")), "an earlier run's file stayed beside this run's log");
            Assert.Equal("the app's last line\n", GateFile.ReadText(Path.Combine(local, GateJourney.AppLog)));
            Assert.Equal("another name\n", GateFile.ReadText(Path.Combine(local, "relaunch", GateJourney.AppLog)));
            Assert.Equal("this run\n", GateFile.ReadText(Path.Combine(Evidence, name, "slate-windows.1.log")));
        }
        finally
        {
            try
            {
                Directory.Delete(local, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>A journey that failed before its app wrote a log says so, and
    /// a fault while keeping never replaces the journey's own failure.</summary>
    [Fact]
    public void AKeepThatFindsNothingOrFaultsLeavesTheJourneysFailure()
    {
        var said = new List<string>();

        InvalidOperationException early = Assert.Throws<InvalidOperationException>(() => GateJourney.RunKeeping(
            Evidence,
            () => [("A_Journey", Logs)],
            () => throw new InvalidOperationException("failed before the launch"),
            () => { },
            said.Add));
        Assert.Equal("failed before the launch", early.Message);
        Assert.Contains(said, line => line.Contains("left no app log", StringComparison.Ordinal));

        InvalidOperationException faulted = Assert.Throws<InvalidOperationException>(() => GateJourney.RunKeeping(
            Evidence,
            () => throw new FormatException("the name could not be made"),
            () => throw new InvalidOperationException("the journey's own failure"),
            () => { },
            said.Add));
        Assert.Equal("the journey's own failure", faulted.Message);
        Assert.Contains(said, line => line.Contains("could not be kept", StringComparison.Ordinal));
    }
}
