// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Canvas;
using SlateWindows.Tests.Support;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W6-1 §E TE-5a: the funnel's spine — the admission table in order,
/// E3's record-before-fallible, the conflict record's construction at
/// refusal, the unindexed commit arm, and the mid-apply displacement
/// receipt.
/// </summary>
public sealed class CanvasMutationFunnelTests
{
    private sealed class Harness
    {
        internal readonly CanvasPublicationSlot Slot = new(CanvasPublication.Seed());
        internal readonly CanvasMutationGate Gate = new();
        internal readonly CanvasUndoStack History = new();
        internal readonly CanvasBusyGate Busy = new();
        internal readonly CanvasFakeMutationSource Writes = new();
        internal readonly CanvasFakeLoadSource Reads = new();
        internal readonly List<CanvasA11yEvent> Announced = [];
        internal CanvasMutationFunnel Funnel = null!;

        internal Harness()
        {
            var population = new CanvasPopulation(null, null, null, null, null, "rev-1");
            _ = Slot.Publish(s => s
                .WithLoaded(
                    new CanvasHandleLease(7, _ => { }),
                    population,
                    CanvasProjectionUnit.Unfiltered(population))
                .WithLoadState(CanvasLoadState.Ready, null));
            History.Rebase("rev-1");
            Funnel = new CanvasMutationFunnel(
                Slot, Gate, History, Busy, Writes,
                new CanvasLoadPipeline(Slot, Reads, onReseeded: null),
                run: job => job(), announce: Announced.Add);
        }

        internal CanvasMutationOperation Operation(string label) => new(
            new CanvasOperationId(label), new object(), null,
            Slot.Current.Loaded!, CanvasMutationEffect.KeepSelection);

        internal CanvasMutationAdmission Apply(string label) =>
            Funnel.Apply(Operation(label), _ => new CanvasAction(label, []), label);
    }

    /// <summary>§G TG-3 (IG-50): an engine refusal that is neither a
    /// conflict nor an unindexed save is its OWN outcome — ApplyRefused
    /// — and the funnel speaks the FD-6 arm with the engine's dynamic
    /// detail, never silence; nothing lands.</summary>
    [Fact]
    public void AnApplyRefusalIsItsOwnOutcomeAndSpeaks()
    {
        var h = new Harness();
        h.Writes.ApplyScript = _ => new VaultException.Io("disk full");
        CanvasMutationOperation operation = h.Operation("color");
        CanvasOperationOutcome? seen = null;
        operation.Completion = outcome => seen = outcome;

        Assert.Equal(
            CanvasMutationAdmission.Admitted,
            h.Funnel.Apply(operation, _ => new CanvasAction("color", []), "color"));

        Assert.Equal(CanvasOperationOutcome.ApplyRefused, seen);
        Assert.Contains(h.Announced, e => e is CanvasA11yEvent.CanvasActionFailed);
        Assert.Null(h.Slot.Current.CommittedUnpresented);
    }

    /// <summary>§G TG-3 (IG-47/IG-46): a refresh whose read throws is
    /// RefreshRefused — the write LANDED unpresented — and retains the
    /// recovery receipt exactly as Unindexed does: the publication names
    /// the operation, the funnel holds the operation itself.</summary>
    [Fact]
    public void ARefreshRefusalRetainsTheReceipt()
    {
        var h = new Harness();
        h.Reads.ReadFault = new VaultException.Io("read failed");
        CanvasMutationOperation operation = h.Operation("color");
        CanvasOperationOutcome? seen = null;
        operation.Completion = outcome => seen = outcome;

        Assert.Equal(
            CanvasMutationAdmission.Admitted,
            h.Funnel.Apply(operation, _ => new CanvasAction("color", []), "color"));

        Assert.Equal(CanvasOperationOutcome.RefreshRefused, seen);
        Assert.Same(operation.Id, h.Slot.Current.CommittedUnpresented);
        Assert.Same(operation, h.Funnel.UnpresentedReceiptForTests);
    }

    /// <summary>The happy transaction: entry recorded with the apply's
    /// successor basis, rows republished on the SAME lease, gate free
    /// after.</summary>
    [Fact]
    public void ACommitRecordsThenRepublishesOnTheSameLease()
    {
        var h = new Harness();
        CanvasHandleLease before = h.Slot.Current.Lease!;
        Assert.Equal(CanvasMutationAdmission.Admitted, h.Apply("create card"));

        Assert.NotNull(h.History.OfferedUndo);
        Assert.Equal("rev-2", h.History.AttachedBasis);
        Assert.Same(before, h.Slot.Current.Lease);
        Assert.Null(h.Gate.Held);
        Assert.Equal(1, h.Writes.Applies);
    }

    /// <summary>E3's order, observed through a refresh that faults:
    /// the entry EXISTS even though the publish never happened — the
    /// commit is never lost to a presentation failure.</summary>
    [Fact]
    public void TheEntryIsRecordedBeforeTheFallibleRefresh()
    {
        var h = new Harness();
        h.Reads.ReadFault = new InvalidOperationException("refresh died");
        Assert.ThrowsAny<Exception>(() => h.Apply("create card"));
        Assert.NotNull(h.History.OfferedUndo);
        Assert.Null(h.Gate.Held);
    }

    /// <summary>A WriteConflict builds the retained record at refusal —
    /// operation, name, pre-conflict snapshot — and announces the
    /// conflict; history does not move.</summary>
    [Fact]
    public void AConflictBuildsTheRecordAndAnnounces()
    {
        var h = new Harness();
        h.Writes.ApplyScript = _ => new VaultException.WriteConflict(
            "current", "expected", 42);
        Assert.Equal(CanvasMutationAdmission.Admitted, h.Apply("edit card"));

        Assert.NotNull(h.Funnel.Conflict);
        Assert.Equal("edit card", h.Funnel.Conflict!.AttemptedName);
        Assert.Equal("pre-conflict", h.Funnel.Conflict.PreConflictSnapshot.ContentHash);
        Assert.Contains(h.Announced, e => e is CanvasA11yEvent.CanvasSaveConflict);
        Assert.Null(h.History.OfferedUndo);
        // And the table refuses the NEXT write while the record stands
        // - AUDIBLY (§E TE-11c): the pending-conflict refusal speaks
        // the conflict's own event again, never silence.
        Assert.Equal(CanvasMutationAdmission.ConflictPending, h.Apply("another"));
        Assert.Equal(
            2,
            h.Announced.Count(e => e is CanvasA11yEvent.CanvasSaveConflict));
    }

    /// <summary>The unindexed commit arm: the entry lands with the
    /// landed hash and the publication is committed-unpresented, which
    /// the admission table then refuses on.</summary>
    [Fact]
    public void ALandedUnindexedWriteRecordsAndBlocksOnRecovery()
    {
        var h = new Harness();
        h.Writes.ApplyScript = _ => new VaultException.SavedButUnindexed(
            "rev-landed", "index step died");
        Assert.Equal(CanvasMutationAdmission.Admitted, h.Apply("create card"));

        Assert.NotNull(h.Slot.Current.CommittedUnpresented);
        Assert.Equal("rev-landed", h.History.AttachedBasis);
        Assert.Equal(CanvasMutationAdmission.RecoveryPending, h.Apply("another"));
    }

    /// <summary>The mid-apply displacement (IE-5's receipt arm): the
    /// entry is retained — quarantined against the successor's basis —
    /// and nothing publishes over the reload.</summary>
    [Fact]
    public void ADisplacedApplyRetainsItsReceiptAndPublishesNothing()
    {
        var h = new Harness();
        CanvasPopulation reloaded = new(null, null, null, null, null, "rev-external");
        h.Writes.OnApply = () =>
        {
            _ = h.Slot.Publish(s => s.WithLoaded(
                new CanvasHandleLease(8, _ => { }),
                reloaded,
                CanvasProjectionUnit.Unfiltered(reloaded)));
            h.History.Rebase("rev-external");
        };
        Assert.Equal(CanvasMutationAdmission.Admitted, h.Apply("edit card"));

        Assert.True(h.History.UndoQuarantined, "the receipt was lost or offered.");
        Assert.Same(reloaded, h.Slot.Current.Population);
        Assert.Null(h.Gate.Held);
    }

    /// <summary>The busy arm: one audible refusal per hold (IE-34) and
    /// refusal-not-queue (ED-5) — the second verb never applies.</summary>
    [Fact]
    public void ABusyGateRefusesAudiblyOncePerHold()
    {
        var h = new Harness();
        CanvasMutationOperation holder = h.Operation("slow");
        Assert.True(h.Gate.TryAcquire(holder));
        Assert.Equal(CanvasMutationAdmission.Busy, h.Apply("eager"));
        Assert.Equal(CanvasMutationAdmission.BusyAlreadyAnnounced, h.Apply("eager 2"));
        Assert.Equal(0, h.Writes.Applies);
        // §E TE-11c: audible means SPOKEN - exactly once per hold.
        Assert.Single(
            h.Announced,
            e => e is CanvasA11yEvent.CanvasBlocked
            {
                Reason: CanvasBlockedReason.ModeBusy,
            });
        h.Gate.Release(holder);
    }

    /// <summary>Codoki on §E TE-11 (the PR review's one finding):
    /// the HISTORY path must take the verb path's landed-but-unindexed
    /// arm - the receipt crosses with its REAL inverse, the publication
    /// marks committed-unpresented, and nothing publishes or speaks
    /// against the stale index (no Undid confirmation).</summary>
    [Fact]
    public void AnUnindexedHistoryApplyCrossesTheReceiptAndBlocksOnRecovery()
    {
        var h = new Harness();
        h.History.PushAndClearRedo(
            new CanvasHistoryEntry(
                "create card", new CanvasAction("undo create card", []), "rev-1"),
            "rev-1");
        CanvasHistorySnapshot snapshot = h.History.SnapshotUndo()!;
        h.Writes.ReportUnindexed = true;

        Assert.Equal(
            CanvasMutationAdmission.Admitted,
            h.Funnel.ApplyHistory(h.Operation("undo"), snapshot, redo: false));

        Assert.NotNull(h.History.OfferedRedo);
        Assert.Null(h.History.OfferedUndo);
        Assert.NotNull(h.Slot.Current.CommittedUnpresented);
        Assert.DoesNotContain(
            h.Announced, e => e is CanvasA11yEvent.CanvasHistoryApplied);
    }

    /// <summary>Plan 47 CB-46 (#2022): an undo or a redo the engine refuses
    /// for any reason but a conflict or an unindexed save (a canvas file set
    /// read-only after the edit) speaks the verb path's arm for an apply the
    /// engine rejects whole, once, with the engine's detail, and its entry
    /// stays offered where it was.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHistoryApplyTheEngineRefusesSpeaksItsDetailAndKeepsItsEntry(bool redo)
    {
        var h = new Harness();
        h.History.PushAndClearRedo(
            new CanvasHistoryEntry(
                "create card", new CanvasAction("undo create card", []), "rev-1"),
            "rev-1");
        if (redo)
        {
            Assert.Equal(
                CanvasMutationAdmission.Admitted,
                h.Funnel.ApplyHistory(h.Operation("undo"), h.History.SnapshotUndo()!, redo: false));
            Assert.NotNull(h.History.OfferedRedo);
        }
        CanvasHistorySnapshot snapshot = (redo ? h.History.SnapshotRedo() : h.History.SnapshotUndo())!;
        var refusal = new VaultException.Io("Access is denied. (os error 5)");
        h.Writes.ApplyScript = _ => refusal;
        h.Announced.Clear();

        Assert.Equal(
            CanvasMutationAdmission.Admitted,
            h.Funnel.ApplyHistory(h.Operation(redo ? "redo" : "undo"), snapshot, redo));

        var failed = Assert.IsType<CanvasA11yEvent.CanvasActionFailed>(Assert.Single(h.Announced));
        Assert.Equal(CanvasFailedAction.CanvasAction, failed.Action);
        Assert.Equal(FailureDetail.Of(refusal), failed.Detail);
        Assert.NotNull(redo ? h.History.OfferedRedo : h.History.OfferedUndo);
        Assert.Null(h.Gate.Held);
    }

    /// <summary>Plan 47 CB-46 (#1955, comment 7258737963, point 3): once its
    /// transaction ends, the funnel holds no admitted operation, and none of
    /// the basis lease and completion that operation carries: after a commit,
    /// a history apply, an apply the engine refuses, and a mode entry, which
    /// admits and releases at once.</summary>
    [Fact]
    public void TheFunnelHoldsNoOperationOnceItsTransactionEnds()
    {
        var h = new Harness();
        Assert.Equal(CanvasMutationAdmission.Admitted, h.Apply("create card"));
        Assert.Null(h.Funnel.AdmittedOperationForTests);

        CanvasHistorySnapshot snapshot = h.History.SnapshotUndo()!;
        Assert.Equal(
            CanvasMutationAdmission.Admitted,
            h.Funnel.ApplyHistory(h.Operation("undo"), snapshot, redo: false));
        Assert.Null(h.Funnel.AdmittedOperationForTests);

        h.Writes.ApplyScript = _ => new VaultException.Io("disk full");
        Assert.Equal(CanvasMutationAdmission.Admitted, h.Apply("color"));
        Assert.Null(h.Funnel.AdmittedOperationForTests);

        CanvasMutationOperation entry = new(
            new CanvasOperationId("enter move"), new object(), null,
            h.Slot.Current.Loaded!, CanvasMutationEffect.KeepSelection,
            modeToken: new object());
        Assert.Equal(CanvasMutationAdmission.Admitted, h.Funnel.AdmitModeEntry(entry));
        Assert.Null(h.Funnel.AdmittedOperationForTests);
    }

    /// <summary>Plan 47 CB-46: a history apply whose refresh throws after its
    /// entry crossed takes the verb path's arm (§G TG-3, IG-47): the write
    /// landed unpresented, the publication names the operation and the funnel
    /// holds it, nothing confirms the undo, and the exception stays inside
    /// the transaction.</summary>
    [Fact]
    public void AHistoryApplyWhoseRefreshThrowsRetainsTheReceipt()
    {
        var h = new Harness();
        h.History.PushAndClearRedo(
            new CanvasHistoryEntry(
                "create card", new CanvasAction("undo create card", []), "rev-1"),
            "rev-1");
        CanvasHistorySnapshot snapshot = h.History.SnapshotUndo()!;
        h.Reads.ReadFault = new VaultException.Io("read failed");
        CanvasMutationOperation operation = h.Operation("undo");

        Assert.Equal(
            CanvasMutationAdmission.Admitted,
            h.Funnel.ApplyHistory(operation, snapshot, redo: false));

        Assert.NotNull(h.History.OfferedRedo);
        Assert.Same(operation.Id, h.Slot.Current.CommittedUnpresented);
        Assert.Same(operation, h.Funnel.UnpresentedReceiptForTests);
        Assert.DoesNotContain(
            h.Announced, e => e is CanvasA11yEvent.CanvasHistoryApplied);
        Assert.Null(h.Gate.Held);
    }

    /// <summary>§F TF-1 (IF-7/IF-8): mode entry is ADMITTED — the
    /// token installs under the held gate, an operation in flight
    /// refuses the entry, and once installed every unmarked verb is
    /// ModeHeld with its sentence.</summary>
    [Fact]
    public void ModeEntryInstallsUnderTheGateAndExcludesBothWays()
    {
        var h = new Harness();
        CanvasMutationOperation holder = h.Operation("in flight");
        Assert.True(h.Gate.TryAcquire(holder));
        var token = new object();
        CanvasMutationOperation entry = new(
            new CanvasOperationId("enter move"), new object(), null,
            h.Slot.Current.Loaded!, CanvasMutationEffect.KeepSelection,
            modeToken: token);
        Assert.Equal(
            CanvasMutationAdmission.Busy, h.Funnel.AdmitModeEntry(entry));
        h.Gate.Release(holder);

        Assert.Equal(
            CanvasMutationAdmission.Admitted, h.Funnel.AdmitModeEntry(entry));
        Assert.Equal(CanvasMutationAdmission.ModeHeld, h.Apply("verb"));
        Assert.Contains(
            h.Announced,
            e => e is CanvasA11yEvent.CanvasBlocked
            {
                Reason: CanvasBlockedReason.ModeBusy,
            });
        h.Funnel.ClearModeToken(token);
        Assert.Equal(CanvasMutationAdmission.Admitted, h.Apply("verb 2"));
    }

    /// <summary>§F TF-1 (F4c): the clear is identity-checked — a
    /// stale clear from an ended mode cannot strip a successor.</summary>
    [Fact]
    public void ClearModeTokenIsIdentityChecked()
    {
        var h = new Harness();
        var token = new object();
        CanvasMutationOperation entry = new(
            new CanvasOperationId("enter move"), new object(), null,
            h.Slot.Current.Loaded!, CanvasMutationEffect.KeepSelection,
            modeToken: token);
        Assert.Equal(
            CanvasMutationAdmission.Admitted, h.Funnel.AdmitModeEntry(entry));

        h.Funnel.ClearModeToken(new object());
        Assert.Equal(CanvasMutationAdmission.ModeHeld, h.Apply("still held"));
        h.Funnel.ClearModeToken(token);
        Assert.Equal(CanvasMutationAdmission.Admitted, h.Apply("freed"));
    }

    /// <summary>§F TF-1 (FD-5's token half): a conflict yields the
    /// token to the resolution, reinstall matches ONLY the suspended
    /// identity, and a forget (the F1a cancel's row) makes a late
    /// reinstall a no-op.</summary>
    [Fact]
    public void SuspendReinstallAndForgetHonorTheIdentity()
    {
        var h = new Harness();
        var token = new object();
        CanvasMutationOperation entry = new(
            new CanvasOperationId("enter move"), new object(), null,
            h.Slot.Current.Loaded!, CanvasMutationEffect.KeepSelection,
            modeToken: token);
        Assert.Equal(
            CanvasMutationAdmission.Admitted, h.Funnel.AdmitModeEntry(entry));

        h.Funnel.SuspendModeToken(token);
        Assert.Equal(CanvasMutationAdmission.Admitted, h.Apply("recovery write"));
        Assert.False(h.Funnel.ReinstallSuspendedModeToken(new object()));
        Assert.True(h.Funnel.ReinstallSuspendedModeToken(token));
        Assert.Equal(CanvasMutationAdmission.ModeHeld, h.Apply("held again"));

        h.Funnel.SuspendModeToken(token);
        h.Funnel.ForgetSuspendedModeToken(token);
        Assert.False(h.Funnel.ReinstallSuspendedModeToken(token));
        Assert.Equal(CanvasMutationAdmission.Admitted, h.Apply("free after forget"));
    }

    /// <summary>§F TF-0: the completion seam end to end — a
    /// submitted operation delivers its terminal outcome to the
    /// completion callback, Installed on the happy path, from the
    /// transaction's own seam.</summary>
    [Fact]
    public void ASubmittedOperationDeliversItsCompletion()
    {
        var h = new Harness();
        var outcomes = new List<CanvasOperationOutcome>();
        CanvasMutationOperation operation = h.Operation("mode commit");
        operation.Completion = outcomes.Add;
        Assert.Equal(
            CanvasMutationAdmission.Admitted,
            h.Funnel.Apply(
                operation, _ => new CanvasAction("mode commit", []), "mode commit"));
        Assert.Equal([CanvasOperationOutcome.Installed], outcomes);

        // The conflict arm reports Conflict, and exactly once.
        var h2 = new Harness();
        var outcomes2 = new List<CanvasOperationOutcome>();
        h2.Writes.ApplyScript = _ => new VaultException.WriteConflict(
            "current", "expected", 42);
        CanvasMutationOperation second = h2.Operation("mode commit 2");
        second.Completion = outcomes2.Add;
        Assert.Equal(
            CanvasMutationAdmission.Admitted,
            h2.Funnel.Apply(
                second, _ => new CanvasAction("mode commit 2", []), "mode commit 2"));
        Assert.Equal([CanvasOperationOutcome.Conflict], outcomes2);
    }

    /// <summary>§E TE-11c (E8a/E2): a not-ready admission SPEAKS the
    /// typed refusal - mac's exact reason table over the publication's
    /// load state.</summary>
    [Fact]
    public void ANotReadyAdmissionSpeaksTheTypedRefusal()
    {
        var h = new Harness();
        _ = h.Slot.Publish(s => s.WithLoadState(CanvasLoadState.Loading, null));
        Assert.Equal(CanvasMutationAdmission.NotReady, h.Apply("early"));
        Assert.Single(
            h.Announced,
            e => e is CanvasA11yEvent.CanvasMutationRefused
            {
                Reason: CanvasMutationRefusal.Opening,
            });
    }

    /// <summary>§E TE-11c (IE-10): the committed-but-unpresented
    /// admission speaks core's RefreshPending sentence - Refresh, not
    /// Reload, because the recovery re-runs the refresh, never the
    /// committed action.</summary>
    [Fact]
    public void ARecoveryPendingAdmissionSpeaksRefreshPending()
    {
        var h = new Harness();
        _ = h.Slot.Publish(s =>
            s.WithCommittedUnpresented(new CanvasOperationId("landed")));
        Assert.Equal(CanvasMutationAdmission.RecoveryPending, h.Apply("blocked"));
        Assert.Single(
            h.Announced,
            e => e is CanvasA11yEvent.CanvasMutationRefused
            {
                Reason: CanvasMutationRefusal.RefreshPending,
            });
    }

    /// <summary>§E TE-11c: a foreign mode transient refuses audibly
    /// with the mode sentence (mac's #521 guard).</summary>
    [Fact]
    public void AForeignModeTokenRefusesAudibly()
    {
        var h = new Harness();
        h.Funnel.SetModeToken(new object());
        Assert.Equal(CanvasMutationAdmission.ModeHeld, h.Apply("verb"));
        Assert.Single(
            h.Announced,
            e => e is CanvasA11yEvent.CanvasBlocked
            {
                Reason: CanvasBlockedReason.ModeBusy,
            });
    }
}
