// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Input;
using SlateWindows.Canvas;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// WB-12 (WD7): a recent vault whose folder holds nothing but Slate's own
/// data (a real <c>.slate</c> folder; the shell's <c>desktop.ini</c> and
/// <c>Thumbs.db</c> ignored) is not opened as an empty vault unasked. Open
/// Recent asks, as mac's alert offers Open Anyway; No says what the folder
/// holds in observable terms — never a claim that the vault was renamed or
/// replaced — keeps the entry and leaves the keys on the welcome view, and
/// Yes opens it (a vault opened and left empty is the same shape). A folder
/// with any other entry opens as before, and a missing one still asks
/// whether to remove it. Plan 47 CB-46 (PR 46-19c): the sentence and the box
/// for a missing one, and for one that holds only Slate's data, name the
/// vault as its welcome button does, never by its path.
/// </summary>
public sealed class RecentVaultsTests
{
    [Fact]
    public void OpeningARecentFolderThatHoldsOnlySlateDataSaysSoAndKeepsTheEntry() => RunSta(() =>
    {
        using var shell = new WelcomeShell();
        shell.ReleaseParks();
        string emptied = shell.StateFolder("emptied");
        Directory.CreateDirectory(Path.Combine(emptied, ".slate"));
        File.WriteAllText(Path.Combine(emptied, ".slate", "workspace.json"), "{}");
        File.WriteAllText(Path.Combine(emptied, "desktop.ini"), "[.ShellClassInfo]");
        RecentVault recent = shell.RecentVaults.Add(RecentVault.FromPath(emptied))[0];
        IInputElement before = Keyboard.FocusedElement;
        shell.Posted.Clear();

        shell.Lifecycle.OpenRecentCommand.Execute(recent);
        shell.WaitForTheOpenToEnd();

        string expected = "The folder for emptied holds only Slate's data (.slate); the vault's files are not here.";
        Assert.Equal(expected, shell.Lifecycle.StatusText);
        Assert.DoesNotContain(emptied, shell.Lifecycle.StatusText, StringComparison.OrdinalIgnoreCase);
        RenderedAnnouncement spoken = Assert.Single(shell.Posted);
        Assert.Equal(expected, spoken.Text);
        Assert.Empty(shell.OpenRequests);
        Assert.Equal(1, shell.SlateOnlyAsks);
        Assert.Equal(0, shell.ConfirmCount);
        Assert.False(shell.Lifecycle.IsVaultOpen);
        Assert.Contains(shell.RecentVaults.Load(), entry => string.Equals(entry.Path, emptied, StringComparison.OrdinalIgnoreCase));
        Assert.True(shell.Shell.WelcomeRoot.IsVisible, "the welcome view gave way");
        Assert.Same(before, Keyboard.FocusedElement);
    });

    [Fact]
    public void ARecentFolderThatHoldsOnlySlateDataOpensWhenTheReaderSaysSo() => RunSta(() =>
    {
        using var shell = new WelcomeShell();
        shell.ReleaseParks();
        shell.OpenSlateOnlyAnyway = true;
        string empty = shell.StateFolder("empty-vault");
        Directory.CreateDirectory(Path.Combine(empty, ".slate"));
        RecentVault recent = shell.RecentVaults.Add(RecentVault.FromPath(empty))[0];

        shell.Lifecycle.OpenRecentCommand.Execute(recent);
        shell.WaitForTheOpenToEnd();

        Assert.Equal(1, shell.SlateOnlyAsks);
        Assert.Equal([empty], shell.OpenRequests);
        Assert.True(shell.Lifecycle.IsVaultOpen);
    });

    [Theory]
    [InlineData("a .slate file, not a folder")]
    [InlineData("a note beside .slate")]
    public void OnlyARealSlateFolderAloneIsAsked(string shape) => RunSta(() =>
    {
        using var shell = new WelcomeShell();
        shell.ReleaseParks();
        string folder = shell.StateFolder("shape");
        if (shape == "a .slate file, not a folder")
        {
            File.WriteAllText(Path.Combine(folder, ".slate"), "not a folder");
            Assert.False(VaultLifecycleViewModel.HoldsOnlySlateData(folder));
            return;
        }

        Directory.CreateDirectory(Path.Combine(folder, ".slate"));
        File.WriteAllText(Path.Combine(folder, "note.md"), "# Note\n");
        RecentVault recent = shell.RecentVaults.Add(RecentVault.FromPath(folder))[0];

        shell.Lifecycle.OpenRecentCommand.Execute(recent);
        shell.WaitForTheOpenToEnd();

        Assert.Equal(0, shell.SlateOnlyAsks);
        Assert.Equal([folder], shell.OpenRequests);
    });

    [Fact]
    public void OpeningARecentFolderWithFilesOpensAsToday() => RunSta(() =>
    {
        using var shell = new WelcomeShell(WelcomeShell.TheFixtureVault);
        shell.ReleaseParks();
        Directory.CreateDirectory(Path.Combine(shell.VaultRoot, ".slate"));
        RecentVault recent = shell.Lifecycle.RecentVaults[0];
        Assert.Equal(shell.VaultRoot, recent.Path);

        shell.Lifecycle.OpenRecentCommand.Execute(recent);
        shell.WaitForTheOpenToEnd();

        Assert.Equal([shell.VaultRoot], shell.OpenRequests);
        Assert.True(shell.Lifecycle.IsVaultOpen);
    });

    [Fact]
    public void AMissingRecentFolderStillAsksToRemove() => RunSta(() =>
    {
        using var shell = new WelcomeShell();
        shell.ReleaseParks();
        string missing = shell.StateFolder("gone", create: false);
        RecentVault recent = shell.RecentVaults.Add(RecentVault.FromPath(missing))[0];

        shell.Lifecycle.OpenRecentCommand.Execute(recent);
        shell.WaitForTheOpenToEnd();

        Assert.Equal(1, shell.ConfirmCount);
        Assert.Equal("Vault not found: gone", shell.Lifecycle.StatusText);
        Assert.Empty(shell.OpenRequests);
        Assert.Contains(shell.RecentVaults.Load(), entry => string.Equals(entry.Path, missing, StringComparison.OrdinalIgnoreCase));
    });

    /// <summary>Two recent vaults that share a name: the missing one is named
    /// by the shortest folder that tells it apart, as its button is, and the
    /// line spoken is the line shown.</summary>
    [Fact]
    public void AMissingRecentFolderThatSharesItsNameIsNamedAsItsButtonIs() => RunSta(() =>
    {
        // Never made: both folders are missing.
        string parent = Path.Combine(Path.GetTempPath(), $"slate-missing-namesakes-{Guid.NewGuid():N}");
        string documents = Path.Combine(parent, "Documents", "Notes");
        string dropbox = Path.Combine(parent, "Dropbox", "Notes");
        using var shell = new WelcomeShell(documents, dropbox);
        shell.ReleaseParks();
        RecentVault recent = Assert.Single(
            shell.Lifecycle.RecentVaults,
            vault => string.Equals(vault.Path, dropbox, StringComparison.OrdinalIgnoreCase));
        shell.Posted.Clear();

        shell.Lifecycle.OpenRecentCommand.Execute(recent);
        shell.WaitForTheOpenToEnd();

        Assert.Equal(1, shell.ConfirmCount);
        Assert.Equal("Vault not found: Notes, in Dropbox", shell.Lifecycle.StatusText);
        Assert.Equal(shell.Lifecycle.StatusText, Assert.Single(shell.Posted).Text);
        Assert.DoesNotContain(parent, shell.Lifecycle.StatusText, StringComparison.OrdinalIgnoreCase);
    });

    /// <summary>The "Vault Not Found" box's question names the vault as its
    /// button does and names no path.</summary>
    [Fact]
    public void TheMissingRecentBoxAsksByTheVaultsNameAndNamesNoPath()
    {
        var notes = new RecentVault(@"C:\Users\me\Documents\Notes", "Notes", 1);
        var alpha = new RecentVault(@"C:\Vaults\Alpha", "Alpha", 2);

        string question = MainWindow.MissingRecentQuestion(notes, [notes, alpha]);

        Assert.Equal("Slate can't find the folder for Notes.\n\nRemove it from Recent Vaults?", question);
        Assert.DoesNotContain(notes.Path, question, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Two recent vaults called Notes whose folders each hold only
    /// Slate's data: the refusal names the opened one among the recent vaults,
    /// as its button does, so a name composed from no list fails here.</summary>
    [Fact]
    public void ARecentFolderThatHoldsOnlySlateDataAndSharesItsNameIsNamedAsItsButtonIs() => RunSta(() =>
    {
        using FixtureVault parent = FixtureVault.Create(0, "slate-only-namesakes");
        string documents = Path.Combine(parent.Root, "Documents", "Notes");
        string dropbox = Path.Combine(parent.Root, "Dropbox", "Notes");
        Directory.CreateDirectory(Path.Combine(documents, ".slate"));
        Directory.CreateDirectory(Path.Combine(dropbox, ".slate"));
        using var shell = new WelcomeShell(documents, dropbox);
        shell.ReleaseParks();
        RecentVault recent = Assert.Single(
            shell.Lifecycle.RecentVaults,
            vault => string.Equals(vault.Path, dropbox, StringComparison.OrdinalIgnoreCase));
        shell.Posted.Clear();

        shell.Lifecycle.OpenRecentCommand.Execute(recent);
        shell.WaitForTheOpenToEnd();

        const string expected = "The folder for Notes, in Dropbox holds only Slate's data (.slate); the vault's files are not here.";
        Assert.Equal(1, shell.SlateOnlyAsks);
        Assert.Equal(expected, shell.Lifecycle.StatusText);
        Assert.Equal(expected, Assert.Single(shell.Posted).Text);
        Assert.DoesNotContain(parent.Root, shell.Lifecycle.StatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(shell.OpenRequests);
    });

    /// <summary>The slate-only box's question names the vault as its button
    /// does and names no path.</summary>
    [Fact]
    public void TheSlateOnlyBoxAsksByTheVaultsNameAndNamesNoPath()
    {
        var notes = new RecentVault(@"C:\Users\me\Documents\Notes", "Notes", 1);
        var alpha = new RecentVault(@"C:\Vaults\Alpha", "Alpha", 2);

        string question = MainWindow.SlateOnlyRecentQuestion(notes, [notes, alpha]);

        Assert.Equal(
            "The folder for Notes holds only Slate's data (.slate); the vault's files are not here.\n\nOpen it anyway?",
            question);
        Assert.DoesNotContain(notes.Path, question, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The slate-only box tells two vaults called Notes apart as
    /// their buttons do.</summary>
    [Fact]
    public void TheSlateOnlyBoxTellsTwoVaultsCalledNotesApart()
    {
        var documents = new RecentVault(@"C:\Users\me\Documents\Notes", "Notes", 1);
        var dropbox = new RecentVault(@"C:\Users\me\Dropbox\Notes", "Notes", 2);

        string question = MainWindow.SlateOnlyRecentQuestion(dropbox, [documents, dropbox]);

        Assert.Equal(
            "The folder for Notes, in Dropbox holds only Slate's data (.slate); the vault's files are not here.\n\nOpen it anyway?",
            question);
        Assert.DoesNotContain(dropbox.Path, question, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The box tells two vaults called Notes apart as their buttons
    /// do, by the shortest folder, not the path.</summary>
    [Fact]
    public void TheMissingRecentBoxTellsTwoVaultsCalledNotesApart()
    {
        var documents = new RecentVault(@"C:\Users\me\Documents\Notes", "Notes", 1);
        var dropbox = new RecentVault(@"C:\Users\me\Dropbox\Notes", "Notes", 2);

        string question = MainWindow.MissingRecentQuestion(dropbox, [documents, dropbox]);

        Assert.Equal("Slate can't find the folder for Notes, in Dropbox.\n\nRemove it from Recent Vaults?", question);
        Assert.DoesNotContain(dropbox.Path, question, StringComparison.OrdinalIgnoreCase);
    }

    private static void RunSta(Action body)
    {
        Func<bool> priorOverlayProbe = CanvasSurfaceView.ShellOverlayIsOpen;
        try
        {
            StaThread.RunPumped(body, TimeSpan.FromSeconds(90), "STA test body timed out.");
        }
        finally
        {
            CanvasSurfaceView.ShellOverlayIsOpen = priorOverlayProbe;
        }
    }
}
