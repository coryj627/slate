// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// §W-E handle lifetime under GC pressure (w0_spec §W0-3 item 2, #715):
// open/close/drop sessions and buffers through both the Dispose and the
// finalizer path, dispose-during-in-flight-call, use-after-Dispose as a
// managed failure. Seeded from the W0-1 probe's session-lifetime and
// stress-gc sections. Moderate sizes on the PR lane; SLATE_CENSUS_FULL=1
// runs the full tier (repo census convention).

using SlateWindows.Tests.Support;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests.Censuses;

[Trait("census", "handle-lifetime")]
public partial class HandleLifetimeCensus
{
    [Fact]
    public void SessionLifecycle_DisposeReopenFinalizerAndUseAfterDispose()
    {
        using var vault = FixtureVault.Create(8);

        var s1 = VaultSession.OpenFilesystem(vault.Root);
        using (var cancel = new CancelToken())
        {
            Assert.Equal(8UL, s1.ScanInitial(cancel).FilesIndexed);
        }
        Assert.Equal(8, s1.ListFiles(FileFilter.MarkdownOnly, new Paging(null, 100), new CancelToken()).Items.Length);
        s1.Dispose();
        s1.Dispose(); // double-Dispose must be a no-op

        // Use-after-Dispose must surface as a managed exception, never a
        // native fault.
        Assert.ThrowsAny<Exception>(() => s1.ListFiles(FileFilter.All, new Paging(null, 1), new CancelToken()));

        // Reopen after close: the sqlite cache must have been released.
        using (var s2 = VaultSession.OpenFilesystem(vault.Root))
        {
            Assert.NotNull(s2.GetFileSummary("note0.md"));
        }

        // Finalizer path: drop without Dispose; collection must not crash
        // and the vault must remain openable.
        OpenAndDrop(vault.Root);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using var s3 = VaultSession.OpenFilesystem(vault.Root);
        Assert.Equal(8UL, s3.ListFiles(FileFilter.All, new Paging(null, 1), new CancelToken()).TotalFiltered);
    }

    private static void OpenAndDrop(string root)
    {
        _ = VaultSession.OpenFilesystem(root);
    }

    [Fact]
    public void GcPressure_ThousandsOfHandlesThroughDisposeAndFinalizerMix()
    {
        // Native release is asserted against the FFI's census live-object
        // counters (census_live_object_counts: each uniffi::Object counts
        // itself live from construction until its Rust Drop). A collected
        // managed wrapper whose finalizer failed to free the native handle
        // leaves the counter high and fails this census — WeakReferences
        // alone would go dead regardless. Wrappers are created in
        // non-inlined helpers so no JIT-held local pins them; the test
        // assembly runs serially (AssemblyInfo) so the process-global
        // counters see only this test's objects.
        var baseline = SlateUniffiMethods.CensusLiveObjectCounts();

        int buffers = CensusTier.Scale(800, 4000);
        var undisposed = new List<WeakReference>();
        for (int i = 0; i < buffers; i++)
        {
            undisposed.AddRange(TouchBufferAndToken(i, disposeEagerly: (i & 1) == 0));
            if (i % 250 == 0)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }

        using var vault = FixtureVault.Create(2);
        int sessions = CensusTier.Scale(30, 120);
        for (int i = 0; i < sessions; i++)
        {
            var weak = OpenSession(vault.Root, dispose: i % 3 != 2);
            if (weak != null)
            {
                undisposed.Add(weak); // every third session finalizer-collected
            }
        }

        // All five uniffi::Object types churn through both paths:
        // populated registries (foreign CommandAction attached) and layout
        // sessions join the buffers/tokens/sessions above.
        int registries = CensusTier.Scale(40, 160);
        for (int i = 0; i < registries; i++)
        {
            undisposed.AddRange(TouchPopulatedRegistry(i, disposeEagerly: (i & 1) == 0));
        }
        using (var layoutVault = FixtureVault.Create(4, "layout"))
        {
            using var layoutHost = VaultSession.OpenFilesystem(layoutVault.Root);
            using var scanToken = new CancelToken();
            layoutHost.ScanInitial(scanToken);
            int layouts = CensusTier.Scale(10, 40);
            for (int i = 0; i < layouts; i++)
            {
                var weak = StartLayout(layoutHost, dispose: (i & 1) == 0);
                if (weak != null)
                {
                    undisposed.Add(weak);
                }
            }
        }

        bool settled = Waiting.WaitFor(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var now = SlateUniffiMethods.CensusLiveObjectCounts();
            // A LEAK IS GROWTH. Equality was wrong: these are
            // process-global counters and this loop forces full
            // collections, so objects that were merely PENDING
            // finalization when the baseline was taken get finalized
            // here and the count legitimately drops BELOW it. The
            // class doc claims serial execution means the counters
            // "see only this test's objects" — serial execution
            // prevents concurrent creation, not another test's
            // unfinalized garbage from being reaped inside this one.
            //
            // Observed on CI: tokens 0 against a baseline of 14, spun
            // the full 15s, then reported "leaked" for a count that
            // had gone DOWN.
            return now.Sessions <= baseline.Sessions
                && now.Buffers <= baseline.Buffers
                && now.CancelTokens <= baseline.CancelTokens
                && now.Registries <= baseline.Registries
                && now.LayoutSessions <= baseline.LayoutSessions;
        }, 15_000);
        var final = SlateUniffiMethods.CensusLiveObjectCounts();
        Assert.True(
            settled,
            "native handles leaked through the finalizer path — live counts " +
            "ROSE above the baseline: " +
            $"sessions {final.Sessions} (baseline {baseline.Sessions}), " +
            $"buffers {final.Buffers} (baseline {baseline.Buffers}), " +
            $"tokens {final.CancelTokens} (baseline {baseline.CancelTokens}), " +
            $"registries {final.Registries} (baseline {baseline.Registries}), " +
            $"layouts {final.LayoutSessions} (baseline {baseline.LayoutSessions})");

        // Secondary managed-retention check: the wrappers themselves must
        // also collect. Foreign CommandAction wrappers become unreachable
        // only after their registry's finalizer released the callback
        // handle-map entry, so collection may take one further GC round —
        // hence the loop; a genuine pin never collects and times out.
        bool wrappersCollected = Waiting.WaitFor(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return undisposed.Count(w => w.IsAlive) <= 1;
        }, 10_000);
        int alive = undisposed.Count(w => w.IsAlive);
        Assert.True(
            wrappersCollected,
            $"managed wrappers pinned: {alive}/{undisposed.Count} finalizer-path wrappers still alive after GC");

        using var reopened = VaultSession.OpenFilesystem(vault.Root);
        using var census = new CancelToken();
        reopened.ScanInitial(census);
        Assert.Equal(2UL, reopened.ListFiles(FileFilter.All, new Paging(null, 1), new CancelToken()).TotalFiltered);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static List<WeakReference> TouchBufferAndToken(int i, bool disposeEagerly)
    {
        var tracked = new List<WeakReference>();
        var buffer = new DocumentBuffer($"note {i} body with some text");
        buffer.ApplyEdit(0, 0, "x");
        var token = new CancelToken();
        if (disposeEagerly)
        {
            buffer.Dispose();
            token.Dispose();
        }
        else
        {
            tracked.Add(new WeakReference(buffer)); // rides the finalizer
            tracked.Add(new WeakReference(token));
        }
        return tracked;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference? OpenSession(string root, bool dispose)
    {
        var s = VaultSession.OpenFilesystem(root);
        if (dispose)
        {
            s.Dispose();
            return null;
        }
        return new WeakReference(s);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static List<WeakReference> TouchPopulatedRegistry(int i, bool disposeEagerly)
    {
        var tracked = new List<WeakReference>();
        var registry = new CommandRegistry();
        var action = new Support.ScriptedAction(() => { });
        _ = registry.Register(
            new Command($"census.gc{i}", "GC", null, null, CommandSection.File), action);
        registry.InvokeById($"census.gc{i}");
        if (disposeEagerly)
        {
            registry.Dispose();
        }
        else
        {
            tracked.Add(new WeakReference(registry)); // rides the finalizer
            tracked.Add(new WeakReference(action)); // retained via the native registry
        }
        return tracked;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference? StartLayout(VaultSession host, bool dispose)
    {
        var layout = host.StartGraphLayout(
            new GraphFilter(false, false, false), new LayoutForces(), new LayoutConfig());
        _ = layout.Tick(1);
        if (dispose)
        {
            layout.Dispose();
            return null;
        }
        return new WeakReference(layout);
    }

    [Fact]
    public void DisposeDuringInFlightScan_CallStillTerminatesWithoutNativeFault()
    {
        CancellationToken fact = StaThread.Current;
        using var vault = FixtureVault.Create(CensusTier.Scale(200, 400));
        var racing = VaultSession.OpenFilesystem(vault.Root);
        using var token = new CancelToken();

        // Synchronize on confirmed native entry: the first FileIndexed
        // callback (dispatched from inside the native scan) signals
        // `entered` and then blocks on `gate`, so Dispose provably races an
        // in-flight native call — no sleep-based guessing.
        using var entered = new ManualResetEventSlim(false);
        using var gate = new ManualResetEventSlim(false);
        var listener = new Support.ProgressRecorder
        {
            OnEvent = e =>
            {
                if (e is ScanProgress.FileIndexed && !entered.IsSet)
                {
                    entered.Set();
                    _ = Parks.Hold(gate, fact);
                }
            },
        };
        var scan = Task.Run(() =>
        {
            try
            {
                racing.ScanInitialWithProgress(token, listener);
                return "completed";
            }
            catch (VaultException.Cancelled)
            {
                return "cancelled";
            }
            catch (Exception ex)
            {
                return $"managed:{ex.GetType().Name}";
            }
        });

        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(30)), "scan never entered native dispatch");
            racing.Dispose(); // while the native call is provably in flight
            token.Cancel();
        }
        finally
        {
            gate.Set();
        }

        // uniffi's call counter must keep the native handle alive until the
        // in-flight call returns — any outcome is fine as long as it's a
        // managed one and the call terminates.
        Assert.True(scan.Wait(TimeSpan.FromSeconds(60)), "dispose-during-scan call did not terminate");
    }
}
