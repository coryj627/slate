// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Graph;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W6-2 PR C (#746), rule W Terms W1, W2 and W6: the application writer —
/// one key for two spellings of a root, the generation reserved at
/// schedule time and admission atomic, the newest outstanding aggregate
/// served to a reopen (a parked write included), a failed write lost, a
/// straggler never overwriting a reopened workspace's write.
/// </summary>
public sealed partial class GraphConfigWriterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"slate-graph-writer-{Guid.NewGuid():N}");

    public GraphConfigWriterTests() => Directory.CreateDirectory(_root);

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

    /// <summary>Term W1 (IPG-2): the key is the lifecycle's identity — a
    /// trailing separator trimmed, a DRIVE ROOT left rooted. A bare TrimEnd
    /// turned "C:\" into the drive-relative "C:", and the store then wrote
    /// beside the process's current directory instead of the vault.</summary>
    [Fact]
    public void TheKeyTrimsATrailingSeparatorAndLeavesARootRooted()
    {
        string root = Path.GetPathRoot(Path.GetFullPath(_root))!;
        string key = GraphConfigWriter.KeyOf(root);
        Assert.True(Path.IsPathFullyQualified(key), $"the root's key '{key}' is not fully qualified");
        Assert.Equal(
            Path.GetFullPath(Path.Combine(root, ".slate", GraphConfigStore.FileName)),
            Path.GetFullPath(Path.Combine(key, ".slate", GraphConfigStore.FileName)));
        // Every other path loses its trailing separator, and the pair the
        // lifecycle calls one vault is one key.
        Assert.Equal(_root, GraphConfigWriter.KeyOf(_root + Path.DirectorySeparatorChar));
        Assert.Equal(
            GraphConfigWriter.KeyOf(_root).ToUpperInvariant(),
            GraphConfigWriter.KeyOf(_root.ToUpperInvariant()));
    }

    /// <summary>Rule W, Term W6 (IPG-35): a FAILED write leaves nothing
    /// outstanding, so the newest aggregate is never a failed one and the
    /// next read is the file's. The outcome and the removal now happen under
    /// ONE lock; between the two locks they used to take, `Newest` could hand
    /// a reopening workspace the aggregate whose write had just failed.
    /// (The interval itself is not observable in process — this asserts the
    /// post-condition the merge guarantees.)</summary>
    [Fact]
    public void AFailedWriteLeavesNothingOutstandingForTheNextReader()
    {
        var writer = new GraphConfigWriter();
        writer.StoreFor = _ => new GraphConfigStore(_root);
        writer.WriteGateForTests = (_, _) => throw new IOException("the disk went away");
        ulong generation = writer.Reserve(_root);
        Assert.True(writer.Enqueue(_root, WithDepth(3), generation).Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, writer.FailedForTests);
        Assert.Null(writer.Newest(_root));
    }

    [Fact]
    public void WriteFailuresReachTheHostLogWithoutPrivateDetails()
    {
        var writer = new GraphConfigWriter
        {
            WriteGateForTests = (_, _) => throw new IOException($"Cannot write {_root}: private-config-detail"),
        };
        using var output = new StringWriter();
        TextWriter original = Console.Error;
        try
        {
            Console.SetError(output);
            Assert.True(writer.Enqueue(_root, WithDepth(3), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            Console.SetError(original);
        }

        string logged = output.ToString();
        Assert.Equal($"SlateWindows.GraphConfigPersistFailed (IOException){Environment.NewLine}", logged);
        Assert.DoesNotContain(_root, logged, StringComparison.Ordinal);
        Assert.DoesNotContain("private-config-detail", logged, StringComparison.Ordinal);
        Assert.Equal(1, writer.FailedForTests);
        Assert.Null(writer.Newest(_root));
    }

    /// <summary>WB-12 (#1475 bullet 1): a write for a vault whose root is
    /// gone is logged as <c>GraphConfigPersistFailed</c>, leaves nothing
    /// outstanding and recreates nothing at the root's path.</summary>
    [Fact]
    public void AMissingRootIsLoggedAsGraphConfigPersistFailed()
    {
        string gone = Path.Combine(_root, "renamed-away");
        var writer = new GraphConfigWriter();
        // HostLog's observer, chained and restored, not a Console.Error swap:
        // facts in other classes swap Console.Error in parallel (Codoki).
        var logged = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Action<string>? previous = HostLog.ObserverForTests;
        HostLog.ObserverForTests = line =>
        {
            previous?.Invoke(line);
            logged.Enqueue(line);
        };
        try
        {
            Assert.True(writer.Enqueue(gone, WithDepth(3), writer.Reserve(gone)).Wait(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            HostLog.ObserverForTests = previous;
        }
        // The root's missing-root arm throws the app's own type (PR 46-19c).
        Assert.Contains("SlateWindows.GraphConfigPersistFailed (AppDirectoryNotFoundException)", logged);
        Assert.DoesNotContain(logged, line => line.Contains(_root, StringComparison.Ordinal));
        Assert.Equal(1, writer.FailedForTests);
        Assert.Null(writer.Newest(gone));
        Assert.False(Directory.Exists(gone), "the write recreated a root that was gone");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvalidUtf8RefusesTheWriteAndLeavesTheQueueUsable(bool withBom)
    {
        var store = new GraphConfigStore(_root);
        store.Write(WithDepth(1));
        // The file can become malformed after writable preferences were
        // loaded, so the write must independently refuse it.
        byte[] original = GraphConfigs.InvalidUtf8(withBom);
        File.WriteAllBytes(store.FilePath, original);
        var writer = new GraphConfigWriter();
        using var output = new StringWriter();
        TextWriter originalError = Console.Error;
        try
        {
            Console.SetError(output);
            Assert.True(writer.Enqueue(_root, WithDepth(3), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            Console.SetError(originalError);
        }

        Assert.Equal(original, File.ReadAllBytes(store.FilePath));
        Assert.Equal(1, writer.FailedForTests);
        Assert.Null(writer.Newest(_root));
        Assert.Equal(0UL, writer.StateForTests(_root).LastWritten);
        Assert.Equal($"SlateWindows.GraphConfigPersistFailed (DecoderFallbackException){Environment.NewLine}", output.ToString());
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(store.FilePath)!, "*.tmp"));

        File.WriteAllText(store.FilePath, SlateUniffiMethods.GraphConfigEncode(WithDepth(1), null));
        Assert.True(writer.Enqueue(_root, WithDepth(2), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(2u, OnDisk().ConnectionsDepth);
        Assert.Equal(2UL, writer.StateForTests(_root).LastWritten);
    }

    /// <summary>Term W6, the other half of IPG-35: an exception the
    /// best-effort filter does NOT name still leaves nothing outstanding.
    /// Moving the removal into the two outcome locks dropped the `finally`
    /// that used to guarantee it, so an unexpected failure stuck the
    /// generation in `Outstanding` for the writer's life and `Newest` went
    /// on offering it (codoki's review of 4a00a3c5).</summary>
    [Fact]
    public void AnUnexpectedWriteFailureAlsoLeavesNothingOutstanding()
    {
        var writer = new GraphConfigWriter();
        writer.StoreFor = _ => new GraphConfigStore(_root);
        writer.WriteGateForTests = (_, _) => throw new InvalidOperationException("not a best-effort failure");
        ulong generation = writer.Reserve(_root);
        Task write = writer.Enqueue(_root, WithDepth(3), generation);
        // It propagates, as an unnamed failure always did — only the
        // the filter names are swallowed.
        AggregateException faulted = Assert.Throws<AggregateException>(() => write.Wait(TimeSpan.FromSeconds(10)));
        Assert.IsType<InvalidOperationException>(faulted.InnerException);
        Assert.Equal(0, writer.FailedForTests);
        Assert.Null(writer.Newest(_root));
    }

    /// <summary>W6-2 PR E (E-10): the inspector's four fields ride the
    /// writer's queue to the file unchanged.</summary>
    [Fact]
    public void TheInspectorsFourFieldsRoundTripThroughTheWriter()
    {
        var writer = new GraphConfigWriter();
        GraphConfig changed = GraphConfigs.WithTheInspectorsFields();
        Assert.True(writer.Enqueue(_root, changed, writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
        GraphConfigs.AssertEqual(changed, OnDisk());
    }

    /// <summary>#1865: another process reading <c>graph.json</c> without
    /// delete sharing (an indexer, a sync client, the shell gate's read
    /// loop) refuses the rename that replaces it. The write waits for the
    /// reader and lands. It used to be logged and lost, so a group query
    /// the reader had typed never reached the file.</summary>
    [Fact]
    public void AWriteWhileAnotherReaderHoldsTheFileLandsWhenItLetsGo()
    {
        var writer = new GraphConfigWriter();
        Assert.True(writer.Enqueue(_root, WithDepth(2), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
        var reader = new FileStream(new GraphConfigStore(_root).FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var held = new List<int>();
        writer.HeldAttemptForTests = attempt =>
        {
            held.Add(attempt);
            reader.Dispose();
        };
        try
        {
            Assert.True(writer.Enqueue(_root, WithDepth(3), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            reader.Dispose();
        }

        Assert.Equal([0], held);
        Assert.Equal(0, writer.FailedForTests);
        Assert.Equal(3u, OnDisk().ConnectionsDepth);
    }

    /// <summary>#1865: a process holding the file with no sharing at all
    /// refuses the write's read of it, and that waits too.</summary>
    [Fact]
    public void AWriteWhileAnotherProcessHoldsTheFileUnsharedLandsWhenItLetsGo()
    {
        var writer = new GraphConfigWriter();
        Assert.True(writer.Enqueue(_root, WithDepth(2), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
        var holder = new FileStream(new GraphConfigStore(_root).FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var held = new List<int>();
        writer.HeldAttemptForTests = attempt =>
        {
            held.Add(attempt);
            holder.Dispose();
        };
        try
        {
            Assert.True(writer.Enqueue(_root, WithDepth(3), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            holder.Dispose();
        }

        Assert.Equal([0], held);
        Assert.Equal(0, writer.FailedForTests);
        Assert.Equal(3u, OnDisk().ConnectionsDepth);
    }

    /// <summary>#1865: the wait is bounded. A file that is never let go
    /// fails the write after the last wait, as any other I/O failure does,
    /// and the queue moves on.</summary>
    [Fact]
    public void AFileThatIsNeverLetGoFailsTheWriteAfterTheWait()
    {
        var writer = new GraphConfigWriter();
        Assert.True(writer.Enqueue(_root, WithDepth(2), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
        var held = new List<int>();
        writer.HeldAttemptForTests = held.Add;
        using (new FileStream(new GraphConfigStore(_root).FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.True(writer.Enqueue(_root, WithDepth(3), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
            // The waits are sleeps, so this is a floor, never a race.
            Assert.True(clock.Elapsed >= GraphConfigWriter.HeldFileWait, $"the write gave up after {clock.Elapsed}");
        }

        Assert.Equal([0, 1, 2, 3, 4, 5], held);
        Assert.Equal(1, writer.FailedForTests);
        Assert.Null(writer.Newest(_root));
        Assert.Equal(2u, OnDisk().ConnectionsDepth);
    }

    /// <summary>#1865 (Codex): the waits don't add up. Under a long hold,
    /// a held write that a newer save of the same vault has superseded
    /// stops waiting, because the newer save carries the whole config. So
    /// only the newest waits out the budget, and a healthy vault's save
    /// queued behind them isn't held for one budget per edit.</summary>
    [Fact]
    public void AHeldWriteThatANewerSaveSupersedesStopsWaiting()
    {
        string other = Path.Combine(_root, "Other vault");
        Directory.CreateDirectory(other);
        var writer = new GraphConfigWriter();
        Assert.True(writer.Enqueue(_root, WithDepth(2), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
        var held = new List<int>();
        Task? second = null;
        Task? healthy = null;
        writer.HeldAttemptForTests = attempt =>
        {
            held.Add(attempt);
            // At the first save's first held attempt: the newer save of
            // this vault, then a healthy vault's save, both behind it.
            if (second is null)
            {
                second = writer.Enqueue(_root, WithDepth(1), writer.Reserve(_root));
                healthy = writer.Enqueue(other, WithDepth(3), writer.Reserve(other));
            }
        };
        using (new FileStream(new GraphConfigStore(_root).FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.True(writer.Enqueue(_root, WithDepth(3), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
            Assert.True(Task.WaitAll([second!, healthy!], TimeSpan.FromSeconds(10)));
        }

        // The first save stopped at its first held attempt; only the
        // second spent the budget.
        Assert.Equal([0, 0, 1, 2, 3, 4, 5], held);
        Assert.Equal(1, writer.SupersededForTests);
        Assert.Equal(1, writer.FailedForTests);
        Assert.Null(writer.Newest(_root));
        Assert.Equal(2u, OnDisk().ConnectionsDepth);
        Assert.Equal(3u, new GraphConfigStore(other).Read().Config.ConnectionsDepth);
    }

    /// <summary>#1865: only a file another process holds is waited for.
    /// Any other I/O failure in the write, here an existing file past the
    /// read bound, fails at once.</summary>
    [Fact]
    public void AnotherIoFailureInTheWriteIsNotWaitedFor()
    {
        string path = new GraphConfigStore(_root).FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[GraphConfigStore.MaxReadBytes + 1]);
        var writer = new GraphConfigWriter();
        var held = new List<int>();
        writer.HeldAttemptForTests = held.Add;
        Assert.True(writer.Enqueue(_root, WithDepth(3), writer.Reserve(_root)).Wait(TimeSpan.FromSeconds(10)));
        Assert.Empty(held);
        Assert.Equal(1, writer.FailedForTests);
        Assert.Equal(GraphConfigStore.MaxReadBytes + 1, new FileInfo(path).Length);
    }

    private static GraphConfig WithDepth(uint depth) => SlateUniffiMethods.GraphConfigDefault() with { ConnectionsDepth = depth };

    private GraphConfig OnDisk() => new GraphConfigStore(_root).Read().Config;

    [Fact]
    public void TwoSpellingsOfOneRootShareOneQueueAndOneGeneration()
    {
        var writer = new GraphConfigWriter();
        string upper = _root.ToUpperInvariant() + Path.DirectorySeparatorChar;
        string lower = _root.ToLowerInvariant();
        Assert.Equal(GraphConfigWriter.KeyOf(upper).ToUpperInvariant(), GraphConfigWriter.KeyOf(lower).ToUpperInvariant());
        Assert.Equal(1UL, writer.Reserve(upper));
        Assert.Equal(2UL, writer.Reserve(lower));
        Assert.Equal(3UL, writer.Reserve(_root));
        writer.Enqueue(upper, WithDepth(2), 2).Wait();
        Assert.Equal(2UL, writer.StateForTests(lower).Admitted);
        Assert.Equal(2UL, writer.StateForTests(lower).LastWritten);
        Assert.Equal(2u, OnDisk().ConnectionsDepth);
    }

    [Fact]
    public void TheGenerationIsReservedAtScheduleTime()
    {
        var writer = new GraphConfigWriter();
        ulong older = writer.Reserve(_root);
        ulong newer = writer.Reserve(_root);
        // The newer hand-off lands first; the older, released after it, is
        // dropped at the call — never queued, never written.
        writer.Enqueue(_root, WithDepth(3), newer).Wait();
        Task dropped = writer.Enqueue(_root, WithDepth(2), older);
        Assert.True(dropped.IsCompleted);
        Assert.Equal(1, writer.DroppedAtEnqueueForTests);
        Assert.Equal(3u, OnDisk().ConnectionsDepth);
        Assert.Equal(newer, writer.StateForTests(_root).LastWritten);
    }

    [Fact]
    public void NewestIsTheHighestOutstandingAndNeverAFailedOrDoomedOne()
    {
        var writer = new GraphConfigWriter();
        using var gate = new ManualResetEventSlim(false);
        using var reached = new ManualResetEventSlim(false);
        bool ranOut = false;
        writer.WriteGateForTests = (_, aggregate) =>
        {
            if (aggregate.ConnectionsDepth == 1)
            {
                reached.Set();
                if (!gate.Wait(TimeSpan.FromSeconds(10)))
                {
                    Volatile.Write(ref ranOut, true);
                }
            }
            if (aggregate.ConnectionsDepth == 3)
            {
                throw new IOException("disk gone");
            }
        };
        ulong second;
        ulong third;
        Task one;
        Task two;
        try
        {
            ulong first = writer.Reserve(_root);
            second = writer.Reserve(_root);
            third = writer.Reserve(_root);
            one = writer.Enqueue(_root, WithDepth(1), first);
            Assert.True(reached.Wait(TimeSpan.FromSeconds(10)), "the first write never parked");
            two = writer.Enqueue(_root, WithDepth(2), second);
            Assert.Equal(2u, writer.Newest(_root)!.ConnectionsDepth);
            // A doomed enqueue — a generation at or below the admitted — changes nothing.
            Task doomed = writer.Enqueue(_root, WithDepth(9), first);
            Assert.True(doomed.IsCompleted);
            Assert.Equal(2u, writer.Newest(_root)!.ConnectionsDepth);
        }
        finally
        {
            gate.Set();
        }
        Assert.True(Task.WaitAll([one, two], TimeSpan.FromSeconds(10)), "the first two writes did not finish within 10 s of their release");
        Assert.False(Volatile.Read(ref ranOut), "the parked first write ran out before its release");
        Assert.Null(writer.Newest(_root));
        Assert.Equal(2u, OnDisk().ConnectionsDepth);
        // A failing write is outstanding until attempted, then gone — never served.
        Task three = writer.Enqueue(_root, WithDepth(3), third);
        Assert.True(three.Wait(TimeSpan.FromSeconds(10)), "the write whose gate throws was not attempted within 10 s");
        Assert.Null(writer.Newest(_root));
        Assert.Equal(1, writer.FailedForTests);
        Assert.Equal(second, writer.StateForTests(_root).LastWritten);
        Assert.Equal(2u, OnDisk().ConnectionsDepth);
    }

    [Fact]
    public void AReopenDuringAnExecutingWriteReadsItsAggregate()
    {
        var writer = new GraphConfigWriter();
        using var gate = new ManualResetEventSlim(false);
        using var reached = new ManualResetEventSlim(false);
        bool ranOut = false;
        writer.WriteGateForTests = (_, _) =>
        {
            reached.Set();
            if (!gate.Wait(TimeSpan.FromSeconds(10)))
            {
                Volatile.Write(ref ranOut, true);
            }
        };
        Task write;
        try
        {
            ulong generation = writer.Reserve(_root);
            write = writer.Enqueue(_root, WithDepth(3), generation);
            // Parked AFTER the dequeue (IGP-11): still outstanding, still served.
            Assert.True(reached.Wait(TimeSpan.FromSeconds(10)));
            Assert.Equal(3u, writer.Newest(_root)!.ConnectionsDepth);
            PumpedDispatcher.Run(() =>
            {
                var reopened = new GraphPreferencesViewModel(_root, writer);
                Assert.Equal(3u, reopened.CurrentConfig.ConnectionsDepth);
                Assert.True(reopened.IsWritable);
                reopened.Shutdown();
            });
        }
        finally
        {
            gate.Set();
        }
        Assert.True(write.Wait(TimeSpan.FromSeconds(10)), "the parked write did not finish within 10 s of its release");
        Assert.False(Volatile.Read(ref ranOut), "the parked write was to be held across the reopen, and its 10 s bound ran out before the release");
        Assert.Equal(3u, OnDisk().ConnectionsDepth);
    }

    /// <summary>Term W6: a reopen during a STRAGGLING write — queued behind
    /// a parked one, not yet dequeued — reads the straggler's aggregate,
    /// the highest outstanding; the parked one is older and not served.</summary>
    [Fact]
    public void AReopenDuringAStragglingWriteReadsTheStragglersAggregate()
    {
        var writer = new GraphConfigWriter();
        using var gate = new ManualResetEventSlim(false);
        using var reached = new ManualResetEventSlim(false);
        bool ranOut = false;
        writer.WriteGateForTests = (_, aggregate) =>
        {
            if (aggregate.ConnectionsDepth == 1)
            {
                reached.Set();
                if (!gate.Wait(TimeSpan.FromSeconds(10)))
                {
                    Volatile.Write(ref ranOut, true);
                }
            }
        };
        Task parked;
        Task straggler;
        try
        {
            parked = writer.Enqueue(_root, WithDepth(1), writer.Reserve(_root));
            Assert.True(reached.Wait(TimeSpan.FromSeconds(10)));
            straggler = writer.Enqueue(_root, WithDepth(3), writer.Reserve(_root));
            Assert.False(straggler.IsCompleted);
            Assert.Equal(2, writer.StateForTests(_root).Outstanding);
            Assert.Equal(3u, writer.Newest(_root)!.ConnectionsDepth);
            PumpedDispatcher.Run(() =>
            {
                var reopened = new GraphPreferencesViewModel(_root, writer);
                Assert.Equal(3u, reopened.CurrentConfig.ConnectionsDepth);
                Assert.True(reopened.IsWritable);
                reopened.Shutdown();
            });
        }
        finally
        {
            gate.Set();
        }
        Assert.True(Task.WaitAll([parked, straggler], TimeSpan.FromSeconds(10)), "the parked write and its straggler did not finish within 10 s of their release");
        Assert.False(Volatile.Read(ref ranOut), "the parked write was to be held across the reopen, and its 10 s bound ran out before the release");
        Assert.Null(writer.Newest(_root));
        Assert.Equal(3u, OnDisk().ConnectionsDepth);
    }

    [Fact]
    public void AFailedWriteIsLostAndTheReopenReadsTheFile()
    {
        var writer = new GraphConfigWriter();
        writer.Enqueue(_root, WithDepth(2), writer.Reserve(_root)).Wait();
        writer.WriteGateForTests = (_, _) => throw new IOException("disk gone");
        writer.Enqueue(_root, WithDepth(3), writer.Reserve(_root)).Wait();
        Assert.Null(writer.Newest(_root));
        PumpedDispatcher.Run(() =>
        {
            var reopened = new GraphPreferencesViewModel(_root, writer);
            Assert.Equal(2u, reopened.CurrentConfig.ConnectionsDepth);
            reopened.Shutdown();
        });
    }

    [Fact]
    public void AStragglerFromAClosedWorkspaceNeverOverwritesAReopenedWorkspacesWrite()
    {
        var writer = new GraphConfigWriter();
        using var gate = new ManualResetEventSlim(false);
        using var reached = new ManualResetEventSlim(false);
        bool ranOut = false;
        writer.WriteGateForTests = (_, aggregate) =>
        {
            if (aggregate.ConnectionsDepth == 1)
            {
                reached.Set();
                if (!gate.Wait(TimeSpan.FromSeconds(10)))
                {
                    Volatile.Write(ref ranOut, true);
                }
            }
        };
        Task straggler;
        Task reopenedWrite = Task.CompletedTask;
        try
        {
            // The closed workspace's straggler, parked in its write.
            straggler = writer.Enqueue(_root, WithDepth(1), writer.Reserve(_root));
            Assert.True(reached.Wait(TimeSpan.FromSeconds(10)));
            // The reopened workspace reads the straggler's aggregate (Term W6),
            // edits, and its write is admitted behind the straggler.
            PumpedDispatcher.Run(() =>
            {
                var reopened = new GraphPreferencesViewModel(_root, writer);
                Assert.Equal(1u, reopened.CurrentConfig.ConnectionsDepth);
                reopened.SetConnectionsDepth(2);
                reopened.Shutdown();
                reopenedWrite = reopened.WhenWritesDrained();
            });
        }
        finally
        {
            gate.Set();
        }
        Assert.True(Task.WaitAll([straggler, reopenedWrite], TimeSpan.FromSeconds(10)), "the straggler and the reopened workspace's write did not finish within 10 s of their release");
        Assert.False(Volatile.Read(ref ranOut), "the parked straggler was to be held across the reopen, and its 10 s bound ran out before the release");
        // The queue is serial and the generations follow edit order: the
        // reopened workspace's write is the last one on disk.
        Assert.Equal(2u, OnDisk().ConnectionsDepth);
        Assert.Equal(0, writer.DroppedAtEnqueueForTests);
    }
}
