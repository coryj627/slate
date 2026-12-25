// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Search;
using A11yEvent = uniffi.slate_uniffi.A11yEvent;
using VaultSession = uniffi.slate_uniffi.VaultSession;

namespace SlateWindows.Tests;

/// <summary>
/// #1869: another process that briefly holds a vault store's file (an
/// indexer, antivirus, a sync client) must not lose the save or make the
/// store unreadable. Any other open handle, whatever it shares, makes the
/// save's replacing rename fail with access denied (5); one that shares
/// nothing makes the read fail with a sharing violation (32). Each store
/// tries again for a short while;
/// its <c>HeldAttemptForTests</c> seam runs at each held attempt, so a fact
/// lets the file go there instead of racing the retries' timing, and
/// <see cref="AnchoredVaultStore.HeldWaitForTests"/> takes each wait in place
/// of its sleep, so a fact reads what a held save really waited. The device
/// stores (preferences, recent vaults) keep the rule for the files they name
/// by path.
/// </summary>
public sealed class HeldVaultStoreFileTests
{
    [Theory]
    [InlineData("workspace")]
    [InlineData("search-recents")]
    [InlineData("sidebar")]
    [InlineData("preferences")]
    [InlineData("recent-vaults")]
    public void ASaveLandsWhenTheProcessHoldingTheFileLetsGoInTime(string kind)
    {
        using FixtureVault fixture = FixtureVault.Create(0, $"held-lands-{kind}");
        IHeldStore store = StoreOf(kind, fixture.Root);
        store.Save("before");
        var held = new List<int>();
        using (FileStream hold = Hold(store.FilePath, FileShare.Read))
        using (new RecordedHeldWaits())
        {
            store.HeldAttempt = attempt =>
            {
                held.Add(attempt);
                hold.Dispose();
            };

            Assert.Null(store.Save("after"));
        }

        Assert.Equal([0], held);
        Assert.Equal("after", StoreOf(kind, fixture.Root).Read());
    }

    [Theory]
    [InlineData("workspace")]
    [InlineData("search-recents")]
    [InlineData("sidebar")]
    public void ASaveThatStaysHeldFailsAfterAShortWaitAndLeavesTheFile(string kind)
    {
        using FixtureVault fixture = FixtureVault.Create(0, $"held-stays-{kind}");
        IHeldStore store = StoreOf(kind, fixture.Root);
        store.Save("before");
        byte[] before = File.ReadAllBytes(store.FilePath);
        var held = new List<int>();
        store.HeldAttempt = held.Add;
        Exception? failure;
        List<TimeSpan> waits;
        using (Hold(store.FilePath, FileShare.Read))
        using (var recorded = new RecordedHeldWaits())
        {
            failure = store.Save("after");
            waits = recorded.Waits;
        }

        Assert.IsAssignableFrom<IOException>(failure);
        Assert.Equal(Enumerable.Range(0, AnchoredVaultStore.BriefHeldFileBackoff.Count), held);
        // The UI thread waits the brief budget and no more: what the save
        // waited, read through the wait seam, is the backoff.
        Assert.Equal(AnchoredVaultStore.BriefHeldFileBackoff, waits);
        Assert.Equal(before, File.ReadAllBytes(store.FilePath));
    }

    /// <summary>A device store's rename over a held file waits its own short
    /// ladder, then fails as any other write failure does.</summary>
    [Theory]
    [InlineData("preferences")]
    [InlineData("recent-vaults")]
    public void ADeviceStoreSaveThatStaysHeldFailsAfterItsBriefWaitsAndLeavesTheFile(string kind)
    {
        using FixtureVault fixture = FixtureVault.Create(0, $"held-device-stays-{kind}");
        IHeldStore store = StoreOf(kind, fixture.Root);
        store.Save("before");
        byte[] before = File.ReadAllBytes(store.FilePath);
        var held = new List<int>();
        store.HeldAttempt = held.Add;
        Exception? failure;
        List<TimeSpan> waits;
        using (Hold(store.FilePath, FileShare.Read))
        using (var recorded = new RecordedHeldWaits())
        {
            failure = store.Save("after");
            waits = recorded.Waits;
        }

        Assert.True(IsPathHold(failure), $"the held save failed with {failure}");
        Assert.Equal(DeviceStoreLadder, waits);
        Assert.Equal(Enumerable.Range(0, DeviceStoreLadder.Length), held);
        Assert.Equal(before, File.ReadAllBytes(store.FilePath));
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.tmp"));
    }

    /// <summary>A process that shares nothing fails the read itself. The
    /// sidebar used to call that unreadable and turn its settings read-only
    /// for the session; search recents used to read it as an empty list and
    /// replace every remembered query with the new one.</summary>
    [Theory]
    [InlineData("search-recents")]
    [InlineData("sidebar")]
    public void AReadThatMeetsANoSharingHoldWaitsForItInsteadOfLosingTheFile(string kind)
    {
        using FixtureVault fixture = FixtureVault.Create(0, $"held-read-{kind}");
        IHeldStore store = StoreOf(kind, fixture.Root);
        store.Save("before");
        var held = new List<int>();
        using (FileStream hold = Hold(store.FilePath, FileShare.None))
        {
            store.HeldAttempt = attempt =>
            {
                held.Add(attempt);
                hold.Dispose();
            };

            Assert.Null(store.Save("after"));
        }

        Assert.Equal([0], held);
        Assert.Equal("after", StoreOf(kind, fixture.Root).Read());
        Assert.Null(store.ReadOnlyReason);
        if (kind == "search-recents")
        {
            Assert.Equal(["after", "before"], new SearchRecentsStore(fixture.Root).Load());
        }
    }

    /// <summary>A no-sharing hold that outlasts the read's wait leaves the
    /// list unknown, and a hold that ends just after it would otherwise let
    /// the save replace every remembered query with the new one.</summary>
    [Fact]
    public void ARecentSearchIsNotSavedOverAListThatCouldNotBeRead()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-recents-unread");
        var store = new SearchRecentsStore(fixture.Root);
        _ = store.Add("one");
        _ = store.Add("two");
        string path = Path.Combine(fixture.Root, ".slate", "search-recents.json");
        byte[] before = File.ReadAllBytes(path);
        FileStream hold = Hold(path, FileShare.None);
        try
        {
            store.BeforeSaveForTests = hold.Dispose;

            IReadOnlyList<string> returned = store.Add("three");

            Assert.Equal(["three"], returned);
            Assert.IsAssignableFrom<IOException>(store.LastSaveError);
        }
        finally
        {
            hold.Dispose();
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(["two", "one"], new SearchRecentsStore(fixture.Root).Load());
    }

    /// <summary>A preference write reads, changes one value and saves. A
    /// reader that shares nothing, met at the read, used to make it read the
    /// defaults and write them over every other preference; the read now
    /// waits the hold out as the rename does.</summary>
    [Fact]
    public void APreferenceWriteKeepsTheOthersWhenItsReadMeetsAHoldThatLetsGoInTime()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-preferences-read");
        string path = Path.Combine(fixture.Root, "preferences.json");
        var store = new AppPreferencesStore(path);
        var chosen = new AppPreferencesState(ReadingLinksOpenInNewTab: false, MathVerbosity: "verbose", Theme: ThemeChoice.Light);
        store.Save(chosen);
        var held = new List<int>();
        using (FileStream hold = Hold(path, FileShare.None))
        using (new RecordedHeldWaits())
        {
            store.HeldAttemptForTests = attempt =>
            {
                held.Add(attempt);
                hold.Dispose();
            };

            store.Save(store.Load() with { CanvasVerbosity = "terse" });
        }

        Assert.Equal(chosen with { CanvasVerbosity = "terse" }, new AppPreferencesStore(path).Load());
        Assert.Equal([0], held);
    }

    /// <summary>An open adds its vault to the list it reads first. A reader
    /// that shares nothing, met at the read, used to make it read no vaults
    /// and save the new one alone over the others; the read now waits the
    /// hold out as the rename does.</summary>
    [Fact]
    public void AnAddedRecentVaultKeepsTheOthersWhenItsReadMeetsAHoldThatLetsGoInTime()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-recent-vaults-read");
        string path = Path.Combine(fixture.Root, "recent-vaults.json");
        var store = new RecentVaultsStore(path);
        var alpha = new RecentVault(@"C:\Vaults\Alpha", "Alpha", 1_700_000_000_000);
        var beta = new RecentVault(@"C:\Vaults\Beta", "Beta", 1_700_000_500_000);
        var gamma = new RecentVault(@"C:\Vaults\Gamma", "Gamma", 1_700_001_000_000);
        store.Save([alpha, beta]);
        var held = new List<int>();
        IReadOnlyList<RecentVault> returned;
        using (FileStream hold = Hold(path, FileShare.None))
        using (new RecordedHeldWaits())
        {
            store.HeldAttemptForTests = attempt =>
            {
                held.Add(attempt);
                hold.Dispose();
            };

            returned = store.Add(gamma);
        }

        Assert.Equal([gamma, alpha, beta], returned);
        Assert.Equal([gamma, alpha, beta], new RecentVaultsStore(path).Load());
        Assert.Equal([0], held);
    }

    /// <summary>The owner's 150 ms for the UI thread (#1869), as a device
    /// store keeps it: a preference write whose read and rename each meet a
    /// hold for their whole ladder waits each ladder once, 140 ms in all, and
    /// leaves the file. The read's holder shares nothing and lets go at the
    /// read's last wait, where a reader that shares reading takes its place:
    /// the read then lands, and the rename stays held.</summary>
    [Fact]
    public void APreferenceWriteHeldAtItsReadAndItsRenameWaitsBothLaddersAndNoMore()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-preferences-budget");
        string path = Path.Combine(fixture.Root, "preferences.json");
        var store = new AppPreferencesStore(path);
        store.Save(new AppPreferencesState(MathVerbosity: "verbose"));
        byte[] before = File.ReadAllBytes(path);
        var held = new List<int>();
        FileStream noSharing = Hold(path, FileShare.None);
        FileStream? reader = null;
        store.HeldAttemptForTests = attempt =>
        {
            held.Add(attempt);
            if (held.Count == DeviceStoreLadder.Length)
            {
                noSharing.Dispose();
                reader = Hold(path, FileShare.Read);
            }
        };
        Exception? failure;
        List<TimeSpan> waits;
        try
        {
            using var recorded = new RecordedHeldWaits();
            failure = Capture(() => store.Save(store.Load() with { CanvasVerbosity = "terse" }));
            waits = recorded.Waits;
        }
        finally
        {
            noSharing.Dispose();
            reader?.Dispose();
        }

        TimeSpan[] bothLadders = [.. DeviceStoreLadder, .. DeviceStoreLadder];
        Assert.True(IsPathHold(failure), $"the held write failed with {failure}");
        Assert.Equal(bothLadders, waits);
        Assert.Equal(TimeSpan.FromMilliseconds(140), waits.Aggregate(TimeSpan.Zero, (sum, wait) => sum + wait));
        Assert.Equal([0, 1, 2, 0, 1, 2], held);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    /// <summary>A preference write whose read gave up on a hold writes
    /// nothing, even when the hold has ended by the save: what it would save
    /// is the defaults and one change, over every other preference. The save
    /// fails with the read's own exception, which DevicePreference and the
    /// editor's setters log, and the next write after the hold lands.</summary>
    [Fact]
    public void APreferenceWriteWhoseReadGaveUpOnAHoldWritesNothingWhenTheHoldEndsBeforeTheSave()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-preferences-unread");
        string path = Path.Combine(fixture.Root, "preferences.json");
        var store = new AppPreferencesStore(path);
        var chosen = new AppPreferencesState(ReadingLinksOpenInNewTab: false, MathVerbosity: "verbose", Theme: ThemeChoice.Light);
        store.Save(chosen);
        byte[] before = File.ReadAllBytes(path);
        var held = new List<int>();
        store.HeldAttemptForTests = held.Add;
        Exception? failure;
        FileStream hold = Hold(path, FileShare.None);
        try
        {
            using var recorded = new RecordedHeldWaits();
            AppPreferencesState state = store.Load();
            // The file is free again before the save: a refusal now comes
            // from the read the store remembers, not from a held rename.
            hold.Dispose();
            failure = Capture(() => store.Save(state with { CanvasVerbosity = "terse" }));
        }
        finally
        {
            hold.Dispose();
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(chosen, new AppPreferencesStore(path).Load());
        Assert.True(IsPathHold(failure), $"the write whose read gave up answered {failure}");
        Assert.Equal([0, 1, 2], held);
        store.Save(store.Load() with { CanvasVerbosity = "terse" });
        Assert.Equal(chosen with { CanvasVerbosity = "terse" }, new AppPreferencesStore(path).Load());
    }

    /// <summary>Guard: the refusal is the next save's only. A save after a
    /// refused one writes what it is given, so a store that kept refusing
    /// would turn this red.</summary>
    [Fact]
    public void APlainSaveAfterARefusedOneLands()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-preferences-after-refusal");
        string path = Path.Combine(fixture.Root, "preferences.json");
        var store = new AppPreferencesStore(path);
        store.Save(new AppPreferencesState(MathVerbosity: "verbose"));
        FileStream hold = Hold(path, FileShare.None);
        try
        {
            using var recorded = new RecordedHeldWaits();
            AppPreferencesState state = store.Load();
            hold.Dispose();
            _ = Capture(() => store.Save(state with { CanvasVerbosity = "terse" }));
        }
        finally
        {
            hold.Dispose();
        }

        var chosen = new AppPreferencesState(CanvasVerbosity: "verbose", Theme: ThemeChoice.Dark);
        store.Save(chosen);
        Assert.Equal(chosen, new AppPreferencesStore(path).Load());
    }

    /// <summary>Guard: the last read decides. A read that gave up, then one
    /// that lands, leaves nothing to refuse, so the save after them lands.</summary>
    [Fact]
    public void ASaveAfterAHeldReadAndThenAGoodReadLands()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-preferences-reread");
        string path = Path.Combine(fixture.Root, "preferences.json");
        var store = new AppPreferencesStore(path);
        var chosen = new AppPreferencesState(MathVerbosity: "verbose", Theme: ThemeChoice.Light);
        store.Save(chosen);
        FileStream hold = Hold(path, FileShare.None);
        try
        {
            using var recorded = new RecordedHeldWaits();
            Assert.Equal(new AppPreferencesState(), store.Load());
        }
        finally
        {
            hold.Dispose();
        }

        AppPreferencesState state = store.Load();
        store.Save(state with { CanvasVerbosity = "terse" });
        Assert.Equal(chosen with { CanvasVerbosity = "terse" }, new AppPreferencesStore(path).Load());
    }

    /// <summary>An add whose read gave up on a hold writes nothing, even when
    /// the hold has ended by the save: it would save the new vault alone over
    /// the others. It fails with the read's own exception, which the open
    /// reports as "Could not save recent vaults", and the next add lands.</summary>
    [Fact]
    public void ARecentVaultAddWhoseReadGaveUpOnAHoldWritesNothingWhenTheHoldEndsBeforeTheSave()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-recent-vaults-unread");
        string path = Path.Combine(fixture.Root, "recent-vaults.json");
        var store = new RecentVaultsStore(path);
        var alpha = new RecentVault(@"C:\Vaults\Alpha", "Alpha", 1_700_000_000_000);
        var beta = new RecentVault(@"C:\Vaults\Beta", "Beta", 1_700_000_500_000);
        var gamma = new RecentVault(@"C:\Vaults\Gamma", "Gamma", 1_700_001_000_000);
        store.Save([alpha, beta]);
        byte[] before = File.ReadAllBytes(path);
        var held = new List<int>();
        store.HeldAttemptForTests = held.Add;
        Exception? failure;
        FileStream hold = Hold(path, FileShare.None);
        try
        {
            using var recorded = new RecordedHeldWaits();
            // The file is free again once the read has answered.
            store.AfterUpdateReadForTests = hold.Dispose;
            failure = Capture(() => store.Add(gamma));
        }
        finally
        {
            hold.Dispose();
        }

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal([alpha, beta], new RecentVaultsStore(path).Load());
        Assert.True(IsPathHold(failure), $"the add whose read gave up answered {failure}");
        Assert.Equal([0, 1, 2], held);
        store.HeldAttemptForTests = null;
        store.AfterUpdateReadForTests = null;
        Assert.Equal([gamma, alpha, beta], store.Add(gamma));
        Assert.Equal([gamma, alpha, beta], new RecentVaultsStore(path).Load());
    }

    /// <summary>A removal whose read gave up on a hold fails instead of
    /// answering no vaults, which emptied the welcome's list and said the
    /// vault was removed while the file kept it. The removal reports "Could
    /// not update recent vaults", and the next removal lands.</summary>
    [Fact]
    public void ARecentVaultRemovalWhoseReadGaveUpOnAHoldFailsAndLeavesTheList()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-recent-vaults-remove");
        string path = Path.Combine(fixture.Root, "recent-vaults.json");
        var store = new RecentVaultsStore(path);
        var alpha = new RecentVault(@"C:\Vaults\Alpha", "Alpha", 1_700_000_000_000);
        var beta = new RecentVault(@"C:\Vaults\Beta", "Beta", 1_700_000_500_000);
        store.Save([alpha, beta]);
        byte[] before = File.ReadAllBytes(path);
        Exception? failure;
        FileStream hold = Hold(path, FileShare.None);
        try
        {
            using var recorded = new RecordedHeldWaits();
            failure = Capture(() => store.Remove(alpha.Path));
        }
        finally
        {
            hold.Dispose();
        }

        Assert.True(IsPathHold(failure), $"the removal whose read gave up answered {failure}");
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal([beta], store.Remove(alpha.Path));
        Assert.Equal([beta], new RecentVaultsStore(path).Load());
    }

    /// <summary>The welcome's removal of a missing recent vault, through Open
    /// Recent, while another process holds the list past the read. It used to
    /// empty the welcome's list and say the vault was removed while the file
    /// kept it; it now says the existing failure sentence, with the read's
    /// detail, and keeps the list. The detail is the system's text for the
    /// hold, which leaves out the list's path (plan 47 CB-46, PR 46-19c).</summary>
    [Fact]
    public void RemovingAMissingRecentVaultWhileTheListIsHeldSaysSoAndKeepsTheList()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-recent-vaults-welcome-remove");
        string path = Path.Combine(fixture.Root, "device-state", "recent-vaults.json");
        var store = new RecentVaultsStore(path);
        var gone = new RecentVault(Path.Combine(fixture.Root, "Gone"), "Gone", 1_700_000_000_000);
        var beta = new RecentVault(@"C:\Vaults\Beta", "Beta", 1_700_000_500_000);
        store.Save([gone, beta]);
        byte[] before = File.ReadAllBytes(path);
        var announced = new List<A11yEvent>();
        using var lifecycle = new VaultLifecycleViewModel(
            pickVault: () => Task.FromResult<string?>(null),
            enqueueUi: action => action(),
            confirmRemoveMissingRecent: _ => Task.FromResult(true),
            recentVaultsStore: store,
            announce: announced.Add);
        Assert.Equal([gone, beta], lifecycle.RecentVaults);
        int listChanges = 0;
        lifecycle.RecentVaultsChanged += (_, _) => listChanges++;
        FileStream hold = Hold(path, FileShare.None);
        try
        {
            using var recorded = new RecordedHeldWaits();
            // Open Recent finds the folder gone, asks, and removes the entry,
            // all before its first wait, so the command ends here.
            lifecycle.OpenRecentCommand.Execute(gone);
        }
        finally
        {
            hold.Dispose();
        }

        A11yEvent.HostComposed spoken = Assert.IsType<A11yEvent.HostComposed>(Assert.Single(announced));
        Assert.DoesNotContain(path, spoken.Text, StringComparison.OrdinalIgnoreCase);
        // The sharing violation's system text, which names no file.
        Assert.Equal(
            "Could not update recent vaults: " + System.Runtime.InteropServices.Marshal.GetPInvokeErrorMessage(32),
            spoken.Text);
        Assert.Equal(spoken.Text, lifecycle.StatusText);
        Assert.Equal([gone, beta], lifecycle.RecentVaults);
        Assert.Equal(0, listChanges);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    /// <summary>An open whose recent-vault add meets a hold past its read:
    /// the hold ends before the add decides, where the add used to save the
    /// opened vault alone over the list. The open still succeeds, says "Could
    /// not save recent vaults" once, and the list keeps its entries. The
    /// session opens synchronously, so the open runs on this thread up to and
    /// through the add, and the read's waits go to this thread's seam; only
    /// the rest of the open is awaited outside it.</summary>
    [Fact]
    public async Task OpeningAVaultWhileTheRecentListIsHeldPastItsReadOpensAndKeepsTheList()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-recent-vaults-welcome-open");
        string vault = Path.Combine(fixture.Root, "Opened");
        Directory.CreateDirectory(vault);
        string path = Path.Combine(fixture.Root, "device-state", "recent-vaults.json");
        var store = new RecentVaultsStore(path);
        var alpha = new RecentVault(@"C:\Vaults\Alpha", "Alpha", 1_700_000_000_000);
        var beta = new RecentVault(@"C:\Vaults\Beta", "Beta", 1_700_000_500_000);
        store.Save([alpha, beta]);
        byte[] before = File.ReadAllBytes(path);
        // The scan after the open may announce from another thread.
        var announced = new System.Collections.Concurrent.ConcurrentQueue<A11yEvent>();
        using var lifecycle = new VaultLifecycleViewModel(
            pickVault: () => Task.FromResult<string?>(null),
            enqueueUi: action => action(),
            confirmRemoveMissingRecent: _ => Task.FromResult(true),
            recentVaultsStore: store,
            announce: announced.Enqueue,
            openSession: root => Task.FromResult(VaultSession.OpenFilesystem(root)));
        Task opening;
        List<TimeSpan> waits;
        FileStream hold = Hold(path, FileShare.None);
        try
        {
            store.AfterUpdateReadForTests = hold.Dispose;
            using var recorded = new RecordedHeldWaits();
            // Runs to its first incomplete await, past the recent-vault add,
            // before it returns; the seam is cleared on this thread.
            opening = lifecycle.OpenVaultAsync(vault);
            waits = recorded.Waits;
        }
        finally
        {
            store.AfterUpdateReadForTests = null;
            hold.Dispose();
        }

        await opening;
        Assert.True(lifecycle.IsVaultOpen);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(DeviceStoreLadder, waits);
        Assert.Single(
            announced.OfType<A11yEvent.HostComposed>(),
            spoken => spoken.Text.StartsWith("Could not save recent vaults: ", StringComparison.Ordinal));
        Assert.Equal([alpha, beta], new RecentVaultsStore(path).Load());
    }

    /// <summary>Access denied at a device store's read is a permission or a
    /// file being deleted, not a hold: the read answers at once instead of
    /// waiting the hold ladder. A folder where the file should be is the
    /// planted case.</summary>
    [Theory]
    [InlineData("preferences")]
    [InlineData("recent-vaults")]
    public void ADeviceStoreReadRefusedForAccessIsNotWaitedOn(string kind)
    {
        using FixtureVault fixture = FixtureVault.Create(0, $"held-device-access-{kind}");
        string path = Path.Combine(fixture.Root, $"{kind}.json");
        Directory.CreateDirectory(path);
        var held = new List<int>();
        using (new RecordedHeldWaits())
        {
            if (kind == "preferences")
            {
                var store = new AppPreferencesStore(path) { HeldAttemptForTests = held.Add };
                Assert.Equal(new AppPreferencesState(), store.Load());
            }
            else
            {
                var store = new RecentVaultsStore(path) { HeldAttemptForTests = held.Add };
                Assert.Empty(store.Load());
            }
        }

        Assert.Empty(held);
    }

    /// <summary>The canvas verbosity menu pick over a preferences file another
    /// process holds: past the rename (access denied), or through the read,
    /// where the store refuses to write (46-19a). The pick holds for the
    /// session and notifies as before, the failure is logged as the other
    /// preference setters log it, nothing leaves the command, and the file
    /// keeps its bytes.</summary>
    [Theory]
    [InlineData(FileShare.Read, "UnauthorizedAccessException")]
    [InlineData(FileShare.None, "IOException")]
    public void TheCanvasVerbosityPickHoldsAndIsLoggedWhenItsSaveIsHeld(FileShare share, string failure)
    {
        using FixtureVault fixture = FixtureVault.Create(0, $"held-canvas-verbosity-{share}");
        string path = Path.Combine(fixture.Root, "preferences.json");
        var store = new AppPreferencesStore(path);
        store.Save(new AppPreferencesState(CanvasVerbosity: "standard", Theme: ThemeChoice.Light));
        byte[] before = File.ReadAllBytes(path);
        var preferences = new global::SlateWindows.Canvas.CanvasPreferencesViewModel(store);
        var raised = new List<string?>();
        preferences.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        using var log = new ObservedLog();
        Exception? escaped;
        FileStream hold = Hold(path, share);
        try
        {
            using var recorded = new RecordedHeldWaits();
            escaped = Capture(() => preferences.SetVerbosityCommand.Execute("terse"));
        }
        finally
        {
            hold.Dispose();
        }

        Assert.Null(escaped);
        Assert.True(preferences.IsVerbosityTerse);
        Assert.Equal(["Verbosity", "IsVerbosityTerse", "IsVerbosityStandard", "IsVerbosityVerbose"], raised);
        Assert.Single(log.Lines, line => line == $"SlateWindows.AppPreferencesPersistFailed ({failure})");
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    /// <summary>The History menu's Show Changes Since Last Open over a
    /// preferences file whose rename stays held: the toggle holds for the
    /// session, the workspace is told, the toggle's sentence is said, the
    /// failure is logged, and nothing leaves the command.</summary>
    [Fact]
    public void TheHistoryChangesToggleHoldsSpeaksAndIsLoggedWhenItsRenameStaysHeld() =>
        ToggleHistoryChangesSinceOpenOverAHold(FileShare.Read, "UnauthorizedAccessException");

    /// <summary>Guard: the same toggle over a file held through its read,
    /// where the store refuses to write (46-19a). The setter already caught
    /// IOException, so this is green before its fix too; it would go red if
    /// the refusal raised another type.</summary>
    [Fact]
    public void TheHistoryChangesToggleAlreadyCatchesTheRefusalAfterAHeldRead() =>
        ToggleHistoryChangesSinceOpenOverAHold(FileShare.None, "IOException");

    [Fact]
    public void TheSidebarsOpeningReadWaitsForANoSharingHoldInsteadOfGoingReadOnly()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-sidebar-load");
        var writer = new SidebarSettingsStore(fixture.Root);
        writer.SetOrganization(SidebarSortMode.CreatedNewest, groupByDate: true);
        string path = Path.Combine(fixture.Root, ".slate", "sidebar.json");
        var store = new SidebarSettingsStore(fixture.Root);
        var held = new List<int>();
        SidebarSettingsSnapshot loaded;
        using (FileStream hold = Hold(path, FileShare.None))
        {
            store.HeldAttemptForTests = attempt =>
            {
                held.Add(attempt);
                hold.Dispose();
            };

            loaded = store.Load();
        }

        Assert.Equal([0], held);
        Assert.Null(loaded.ReadOnlyReason);
        Assert.Equal(SidebarSortMode.CreatedNewest, loaded.SortMode);
    }

    /// <summary>A no-sharing hold that outlasts the wait fails that one
    /// update, as any write failure does, but the file isn't unreadable: the
    /// store stays writable, and the next update after the hold lands (Codex
    /// on #1869: it used to latch read-only until Retry).</summary>
    [Fact]
    public void ASidebarUpdateThatStaysHeldFailsWithoutMakingTheSettingsReadOnly()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-sidebar-update");
        var store = new SidebarHeldStore(fixture.Root);
        Assert.Null(store.Save("before"));
        Exception? failure;
        using (Hold(store.FilePath, FileShare.None))
        {
            failure = store.Save("during");
        }

        Assert.IsAssignableFrom<IOException>(failure);
        Assert.Null(store.ReadOnlyReason);
        Assert.Null(store.Save("after"));
        Assert.Equal("after", store.Read());
    }

    /// <summary>The opening read fails closed while the file stays held:
    /// a session that couldn't read the pins must not write over them, so
    /// the settings are read-only until they're read again (the sidebar's
    /// Retry), which then succeeds.</summary>
    [Fact]
    public void TheSidebarsOpeningReadFailsClosedWhileTheFileStaysHeldAndRecoversOnTheNextRead()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-sidebar-load-stays");
        new SidebarSettingsStore(fixture.Root).SetOrganization(SidebarSortMode.CreatedNewest, groupByDate: true);
        string path = Path.Combine(fixture.Root, ".slate", "sidebar.json");
        var store = new SidebarSettingsStore(fixture.Root);
        SidebarSettingsSnapshot held;
        using (Hold(path, FileShare.None))
        {
            held = store.Load();
        }

        Assert.NotNull(held.ReadOnlyReason);
        SidebarSettingsSnapshot again = store.Load();
        Assert.Null(again.ReadOnlyReason);
        Assert.Equal(SidebarSortMode.CreatedNewest, again.SortMode);
    }

    /// <summary>One budget per operation (Codex on #1869): an update whose
    /// lock and write both meet a hold waits the brief backoff once in all,
    /// not once per step.</summary>
    [Fact]
    public void AnUpdateWhoseStepsEachMeetAHoldWaitsOneBudgetInAll()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "held-sidebar-budget");
        var store = new SidebarSettingsStore(fixture.Root);
        store.SetOrganization(SidebarSortMode.CreatedNewest, groupByDate: true);
        string directory = Path.Combine(fixture.Root, ".slate");
        // Another Slate holds the lock for the first two waits; a reader that
        // shares reading only holds the settings throughout.
        FileStream lockHold = Hold(Path.Combine(directory, "sidebar.json.lock"), FileShare.None);
        using FileStream fileHold = Hold(Path.Combine(directory, "sidebar.json"), FileShare.Read);
        var held = new List<int>();
        store.HeldAttemptForTests = wait =>
        {
            held.Add(wait);
            if (wait == 1)
            {
                lockHold.Dispose();
            }
        };
        try
        {
            Assert.Throws<IOException>(() => store.SetOrganization(SidebarSortMode.NameDescending, groupByDate: false));
        }
        finally
        {
            lockHold.Dispose();
        }

        Assert.Equal(Enumerable.Range(0, AnchoredVaultStore.BriefHeldFileBackoff.Count), held);
    }

    /// <summary>#1869's 150 ms for the UI thread, split between a device
    /// store's two steps: its read and its rename each wait 10, 20 and 40 ms,
    /// so a write that meets a hold at both waits 140 ms in all.</summary>
    private static readonly TimeSpan[] DeviceStoreLadder =
    [
        TimeSpan.FromMilliseconds(10),
        TimeSpan.FromMilliseconds(20),
        TimeSpan.FromMilliseconds(40),
    ];

    /// <summary>The HRESULT of a sharing violation (Win32 32).</summary>
    private const int SharingViolation = unchecked((int)0x80070020);

    internal static FileStream Hold(string path, FileShare share) =>
        new(path, FileMode.Open, FileAccess.Read, share);

    /// <summary>A device store's held failure: a replacing rename over a file
    /// another process has open is access denied, whatever the handle shares,
    /// which .NET raises as <see cref="UnauthorizedAccessException"/>; the open
    /// of a file shared with nothing is a sharing violation.</summary>
    private static bool IsPathHold(Exception? failure) =>
        failure is UnauthorizedAccessException or IOException { HResult: SharingViolation };

    private static IHeldStore StoreOf(string kind, string root) => kind switch
    {
        "workspace" => new WorkspaceStore(root),
        "search-recents" => new SearchRecentsHeldStore(root),
        "sidebar" => new SidebarHeldStore(root),
        "preferences" => new PreferencesHeldStore(root),
        "recent-vaults" => new RecentVaultsHeldStore(root),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>One store under test: a save of a marker value that answers
    /// its failure, the marker read back, and the store's held seam.</summary>
    private interface IHeldStore
    {
        string FilePath { get; }

        Action<int>? HeldAttempt { set; }

        string? ReadOnlyReason { get; }

        Exception? Save(string marker);

        string? Read();
    }

    private sealed class WorkspaceStore(string root) : IHeldStore
    {
        private readonly WorkspacePersistence _store = new(root);

        public string FilePath { get; } = Path.Combine(root, ".slate", "workspace.json");

        public Action<int>? HeldAttempt { set => _store.HeldAttemptForTests = value; }

        public string? ReadOnlyReason => null;

        public Exception? Save(string marker) => Capture(() => _store.Save(Snapshot(marker)));

        public string? Read() => _store.Load()?.ActiveLeaf;

        private static WorkspaceSnapshot Snapshot(string activeLeaf)
        {
            Guid groupId = Guid.NewGuid();
            Guid tabId = Guid.NewGuid();
            var tab = new WorkspaceTabState(tabId, new WorkspaceItemState(WorkspaceItemKind.Markdown, "note0.md"));
            return new WorkspaceSnapshot(
                WorkspacePersistence.SchemaVersion,
                groupId,
                new WorkspaceGroupState(groupId, tabId, [tab]),
                activeLeaf,
                []);
        }
    }

    private sealed class SearchRecentsHeldStore(string root) : IHeldStore
    {
        private readonly SearchRecentsStore _store = new(root);

        public string FilePath { get; } = Path.Combine(root, ".slate", "search-recents.json");

        public Action<int>? HeldAttempt { set => _store.HeldAttemptForTests = value; }

        public string? ReadOnlyReason => null;

        public Exception? Save(string marker)
        {
            _ = _store.Add(marker);
            return _store.LastSaveError;
        }

        public string? Read() => _store.Load().FirstOrDefault();
    }

    private sealed class SidebarHeldStore(string root) : IHeldStore
    {
        private readonly SidebarSettingsStore _store = new(root);

        public string FilePath { get; } = Path.Combine(root, ".slate", "sidebar.json");

        public Action<int>? HeldAttempt { set => _store.HeldAttemptForTests = value; }

        public string? ReadOnlyReason => _store.ReadOnlyReason;

        // The marker is a shortcut path, which survives a read back.
        public Exception? Save(string marker) =>
            Capture(() => _store.SetShortcuts([new SidebarShortcutState("file", $"{marker}.md")]));

        public string? Read() =>
            new SidebarSettingsStore(root).Load().Shortcuts.SingleOrDefault()?.Path is string path
                ? Path.GetFileNameWithoutExtension(path)
                : null;
    }

    /// <summary>The device preferences, in a file under the fixture's folder.
    /// The marker is the canvas verbosity, which a read keeps as written.</summary>
    private sealed class PreferencesHeldStore(string root) : IHeldStore
    {
        private readonly AppPreferencesStore _store = new(Path.Combine(root, "preferences.json"));

        public string FilePath { get; } = Path.Combine(root, "preferences.json");

        public Action<int>? HeldAttempt { set => _store.HeldAttemptForTests = value; }

        public string? ReadOnlyReason => null;

        // A preference write as the setters make one: read, change one, save.
        public Exception? Save(string marker) =>
            Capture(() => _store.Save(_store.Load() with { CanvasVerbosity = marker }));

        public string? Read() => new AppPreferencesStore(FilePath).Load().CanvasVerbosity;
    }

    /// <summary>The device's recent vaults, in a file under the fixture's
    /// folder. The marker is the newest entry's display name, added as an
    /// open adds it.</summary>
    private sealed class RecentVaultsHeldStore(string root) : IHeldStore
    {
        private readonly RecentVaultsStore _store = new(Path.Combine(root, "recent-vaults.json"));

        public string FilePath { get; } = Path.Combine(root, "recent-vaults.json");

        public Action<int>? HeldAttempt { set => _store.HeldAttemptForTests = value; }

        public string? ReadOnlyReason => null;

        public Exception? Save(string marker) =>
            Capture(() => _store.Add(new RecentVault($@"C:\Vaults\{marker}", marker, 1_700_000_000_000)));

        public string? Read() => new RecentVaultsStore(FilePath).Load().FirstOrDefault()?.DisplayName;
    }

    /// <summary>Runs Show Changes Since Last Open through its command over a
    /// preferences file held with <paramref name="share"/>, and asserts what
    /// the reader keeps: the toggle, its notification and the workspace's
    /// mirror, the toggle's sentence, one <paramref name="failure"/> log line
    /// and the file's bytes.</summary>
    private static void ToggleHistoryChangesSinceOpenOverAHold(FileShare share, string failure)
    {
        using FixtureVault fixture = FixtureVault.Create(0, $"held-history-toggle-{share}");
        string path = Path.Combine(fixture.Root, "preferences.json");
        var store = new AppPreferencesStore(path);
        store.Save(new AppPreferencesState(CanvasVerbosity: "verbose", Theme: ThemeChoice.Light));
        byte[] before = File.ReadAllBytes(path);
        var announced = new List<A11yEvent>();
        using var preferences = new EditorPreferencesViewModel(
            announced.Add,
            new FakeEditorSpellingService(),
            preferencesStore: store);
        var mirrored = new List<bool>();
        preferences.HistoryShowChangesSinceOpenChanged += mirrored.Add;
        var raised = new List<string?>();
        preferences.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        announced.Clear();
        using var log = new ObservedLog();
        Exception? escaped;
        FileStream hold = Hold(path, share);
        try
        {
            using var recorded = new RecordedHeldWaits();
            escaped = Capture(() => preferences.ToggleHistoryChangesSinceOpenCommand.Execute(null));
        }
        finally
        {
            hold.Dispose();
        }

        Assert.Null(escaped);
        Assert.True(preferences.HistoryShowChangesSinceOpen);
        Assert.Equal(["HistoryShowChangesSinceOpen"], raised);
        Assert.Equal([true], mirrored);
        A11yEvent.HostComposed spoken = Assert.IsType<A11yEvent.HostComposed>(Assert.Single(announced));
        Assert.Equal("Changes since last open shown in History.", spoken.Text);
        Assert.Single(log.Lines, line => line == $"SlateWindows.AppPreferencesPersistFailed ({failure})");
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    /// <summary>The diagnostics written while it lives, through HostLog's
    /// observer, chained and restored as GraphConfigWriterTests does: lines
    /// may be written on other threads.</summary>
    private sealed class ObservedLog : IDisposable
    {
        private readonly Action<string>? _previous = HostLog.ObserverForTests;

        public ObservedLog() => HostLog.ObserverForTests = line =>
        {
            _previous?.Invoke(line);
            Lines.Enqueue(line);
        };

        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();

        public void Dispose() => HostLog.ObserverForTests = _previous;
    }

    /// <summary>Takes this thread's held-file waits in place of their sleeps
    /// and keeps them, until disposed.</summary>
    private sealed class RecordedHeldWaits : IDisposable
    {
        public RecordedHeldWaits() => AnchoredVaultStore.HeldWaitForTests = Waits.Add;

        public List<TimeSpan> Waits { get; } = [];

        public void Dispose() => AnchoredVaultStore.HeldWaitForTests = null;
    }

    private static Exception? Capture(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }
}
