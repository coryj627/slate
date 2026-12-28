// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using uniffi.slate_uniffi;

namespace SlateWindows.Canvas;

/// <summary>The admission answer a verb's surface acts on: admitted,
/// or the typed refusal it announces-or-not (the busy arm consults
/// the TE-4 gate; every refusal keeps the surface's state).</summary>
internal enum CanvasMutationAdmission
{
    Admitted,
    NotReady,
    RecoveryPending,
    ConflictPending,
    ModeHeld,
    Busy,
    BusyAlreadyAnnounced,
    Stale,
}

/// <summary>
/// W6-1 §E TE-5: THE FUNNEL — the one `canvas_apply` call site (R-A).
/// Admission is E2's table in order; the transaction is E3's order
/// with the gate held throughout: apply (through the lease, currency
/// re-checked inside the FFI lock) → the history entry RECORDED
/// before anything fallible → refresh rows → ONE publish installing
/// rows and the effect-plan seat → release. A WriteConflict builds
/// the retained record with the pre-conflict snapshot taken at
/// refusal; a landed-but-unindexed write records its entry and marks
/// the publication committed-unpresented; a lease displaced mid-apply
/// still records its entry (which self-quarantines on the successor's
/// basis — TE-1's IE-5 receipt ruling) and publishes nothing.
/// </summary>
internal sealed class CanvasMutationFunnel(
    CanvasPublicationSlot slot,
    CanvasMutationGate gate,
    CanvasUndoStack history,
    CanvasBusyGate busy,
    ICanvasMutationSource writes,
    CanvasLoadPipeline pipeline,
    Action<Action> run,
    Action<CanvasA11yEvent> announce)
{
    private CanvasConflictRecord? _conflict;
    private object? _modeToken;

    private object? _suspendedModeToken;

    /// <summary>The resolving door's pass-through (IE-14): an
    /// Overwrite's own apply carries it in the mode-token slot.</summary>
    internal static readonly object ConflictResolutionToken = new();

    /// <summary>The standing conflict record, if any — the document's
    /// conflict value (IE-18) and the recovery surface read it.</summary>
    internal CanvasConflictRecord? Conflict => _conflict;

    /// <summary>PR F's seam: the live mode's token; a foreign token
    /// refuses out-of-band writes (IE-7).</summary>
    internal void SetModeToken(object? token) => _modeToken = token;

    /// <summary>E2's admission table, in order, then E3's transaction
    /// scheduled on the run seam. The answer is the ADMISSION;
    /// completion reaches the world through the collaborators.
    /// PREPARATION runs inside the transaction, under the gate and the
    /// SAME lease hold as the apply (round 1's #5: a placement or
    /// lookup outside the write boundary goes stale between query and
    /// write) — `prepare` receives the handle and answers the action,
    /// or null to refuse after its own typed announcement.</summary>
    internal CanvasMutationAdmission Apply(
        CanvasMutationOperation operation,
        Func<ulong, CanvasAction?> prepare,
        string name,
        Func<CanvasA11yEvent>? confirm = null)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(prepare);
        ArgumentNullException.ThrowIfNull(name);

        CanvasMutationAdmission admission = AdmitAndAcquire(operation);
        if (admission != CanvasMutationAdmission.Admitted)
        {
            AnnounceAdmission(admission);
            return admission;
        }

        run(() => Transact(operation, prepare, name, confirm));
        return CanvasMutationAdmission.Admitted;
    }

    /// <summary>E2's ladder, shared by the verb and history
    /// entrypoints: Admitted means the GATE IS HELD and the caller
    /// must schedule a transaction that releases it.</summary>
    private CanvasMutationAdmission AdmitAndAcquire(CanvasMutationOperation operation)
    {
        CanvasPublication now = slot.Current;
        if (now.Retired || now.LoadState != CanvasLoadState.Ready
            || now.Loaded?.Population.IsEditable != true)
        {
            return CanvasMutationAdmission.NotReady;
        }
        if (now.CommittedUnpresented is not null)
        {
            return CanvasMutationAdmission.RecoveryPending;
        }
        if (_conflict is { Terminal: false }
            && !ReferenceEquals(operation.ModeToken, ConflictResolutionToken))
        {
            return CanvasMutationAdmission.ConflictPending;
        }
        if (_modeToken is not null && !ReferenceEquals(operation.ModeToken, _modeToken))
        {
            return CanvasMutationAdmission.ModeHeld;
        }
        if (!operation.IsCurrentAgainst(now))
        {
            return CanvasMutationAdmission.Stale;
        }
        if (!gate.TryAcquire(operation))
        {
            CanvasMutationOperation? holder = gate.Held;
            return holder is not null && busy.ShouldAnnounce(holder)
                ? CanvasMutationAdmission.Busy
                : CanvasMutationAdmission.BusyAlreadyAnnounced;
        }
        // §F TF-1 (IF-7): the ladder read the token BEFORE acquiring,
        // and a mode can install between the read and the acquire — an
        // operation that admitted through that window would refresh
        // through a transient it never owned. Re-ask both stateful
        // questions UNDER the held gate; a mismatch releases and
        // refuses with the same arm the pre-read would have used.
        if (_modeToken is not null
            && !ReferenceEquals(operation.ModeToken, _modeToken))
        {
            gate.Release(operation);
            return CanvasMutationAdmission.ModeHeld;
        }
        if (_conflict is { Terminal: false }
            && !ReferenceEquals(operation.ModeToken, ConflictResolutionToken))
        {
            gate.Release(operation);
            return CanvasMutationAdmission.ConflictPending;
        }
        // Plan 47 CB-37 (Codex round 1, I1): the selected intent's revision
        // at the gesture, read on the dispatcher with the rest of the
        // ladder, so the refresh can tell a selection the reader made while
        // it ran from the one the verb acted on.
        _admittedOperation = operation;
        _admittedRevision = now.SelectedIntentRevision;
        return CanvasMutationAdmission.Admitted;
    }

    private CanvasMutationOperation? _admittedOperation;

    private long _admittedRevision;

    /// <summary>The operation the funnel still holds from its last
    /// admission, if any.</summary>
    internal CanvasMutationOperation? AdmittedOperationForTests => _admittedOperation;

    /// <summary>§F TF-1 (IF-8): mode entry's preflight — the same
    /// ladder, and on Admitted the mode token installs UNDER the held
    /// gate before it releases, so no admitted operation can be in
    /// flight when the token lands and none can admit past it after.
    /// Every refusal speaks its §E sentence. The caller must check
    /// the C machine's own AdmitsEntry FIRST (M7's rejection arm owns
    /// the active-mode case), and must roll the token back via
    /// <see cref="ClearModeToken"/> if the machine then refuses.</summary>
    internal CanvasMutationAdmission AdmitModeEntry(CanvasMutationOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (operation.ModeToken is null)
        {
            throw new CanvasLeaseViolationException(
                "a mode entry preflight requires the mode's token on the operation");
        }
        CanvasMutationAdmission admission = AdmitAndAcquire(operation);
        if (admission != CanvasMutationAdmission.Admitted)
        {
            AnnounceAdmission(admission);
            return admission;
        }
        _modeToken = operation.ModeToken;
        Release(operation);
        return CanvasMutationAdmission.Admitted;
    }

    /// <summary>§F TF-1 (F4c): the identity-checked clear — only the
    /// token that holds may clear, so a stale clear from an ended mode
    /// cannot strip a successor's hold. Every row of the clear table
    /// routes here: installed success, no-effect Return, Esc, the F1a
    /// cancels, restoration failure, and the entry rollback.</summary>
    internal void ClearModeToken(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (ReferenceEquals(_modeToken, token))
        {
            _modeToken = null;
        }
    }

    /// <summary>§F TF-10 (IF-30): whether a mode's token is
    /// SUSPENDED — the conflict yielded it and the transient is
    /// frozen. Steps and presets gate on this; the ladder already
    /// refuses everything that submits.</summary>
    internal bool ModeSuspended => _suspendedModeToken is not null;

    /// <summary>§F TF-10 (IF-30): the suspended column's one voice —
    /// a gated step or preset speaks the ladder's own ConflictPending
    /// sentence, never a second phrasing.</summary>
    internal void AnnounceConflictPending() =>
        AnnounceAdmission(CanvasMutationAdmission.ConflictPending);

    /// <summary>§F TF-1 (FD-5, the token half): the conflict
    /// completion YIELDS the mode's token so the recovery's writes pass
    /// through <see cref="ConflictResolutionToken"/>; the suspended
    /// identity is remembered so resolution-continuation can reinstall
    /// it — and ONLY it: a reload's F1a cancel forgets the identity,
    /// so a late reinstall finds a mismatch and no-ops.</summary>
    internal void SuspendModeToken(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (ReferenceEquals(_modeToken, token))
        {
            _modeToken = null;
            _suspendedModeToken = token;
        }
    }

    /// <summary>The reinstall half of <see cref="SuspendModeToken"/>.</summary>
    internal bool ReinstallSuspendedModeToken(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (!ReferenceEquals(_suspendedModeToken, token))
        {
            return false;
        }
        _suspendedModeToken = null;
        _modeToken = token;
        return true;
    }

    /// <summary>Forget a suspended identity (the F1a cancel's row).</summary>
    internal void ForgetSuspendedModeToken(object token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (ReferenceEquals(_suspendedModeToken, token))
        {
            _suspendedModeToken = null;
        }
    }

    /// <summary>§E TE-11 (ED-1): the history entrypoint — the same
    /// admission ladder, then the checked-out inverse through the same
    /// transaction seam. The RECORD step is the checkout's commit
    /// (E3's order intact): the receipt crosses to the OPPOSITE stack
    /// and the redo pile survives, which is what the verb path's
    /// clear-redo recording must never do here.</summary>
    internal CanvasMutationAdmission ApplyHistory(
        CanvasMutationOperation operation,
        CanvasHistorySnapshot snapshot,
        bool redo)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(snapshot);
        CanvasMutationAdmission admission = AdmitAndAcquire(operation);
        if (admission != CanvasMutationAdmission.Admitted)
        {
            AnnounceAdmission(admission);
            return admission;
        }
        run(() => TransactHistory(operation, snapshot, redo));
        return CanvasMutationAdmission.Admitted;
    }

    private void TransactHistory(
        CanvasMutationOperation operation,
        CanvasHistorySnapshot snapshot,
        bool redo)
    {
        try
        {
            if (!history.TryCheckOut(snapshot))
            {
                // The stack moved since the snapshot (a raced
                // mutation, a rebase): nothing left its pile, and
                // the blocked arm is mac's own answer.
                AnnounceHistoryBlocked(redo);
                return;
            }
            CanvasApplyResult? result = null;
            VaultException? refusal = null;
            bool ran = operation.Basis.Lease.Invoke(
                () => operation.IsCurrentAgainst(slot.Current),
                handle =>
                {
                    try
                    {
                        result = writes.Apply(handle, snapshot.Entry.Inverse);
                    }
                    catch (VaultException e)
                    {
                        refusal = e;
                    }
                });
            if (!ran || refusal is VaultException.WriteConflict)
            {
                // Displaced, or the disk moved under the entry: the
                // entry returns EXACTLY where it was (IE-9) and stays
                // poppable after the reload rebases or quarantines it
                // — mac's t3 rule through the stricter machinery.
                history.RestoreCheckout();
                AnnounceHistoryBlocked(redo);
                return;
            }
            if (refusal is VaultException.SavedButUnindexed unindexed)
            {
                // A landed write IS a commit (TE-0's boundary); the
                // successor's inverse is unknown on this arm, so the
                // empty action self-quarantines the moment anything
                // moves — the verb path's arm, checkout-shaped.
                history.CommitCheckout(
                    new CanvasHistoryEntry(
                        snapshot.Entry.Name,
                        new CanvasAction(snapshot.Entry.Name, []),
                        unindexed.newContentHash),
                    unindexed.newContentHash);
                MarkUnpresented(operation);
                return;
            }
            if (refusal is not null)
            {
                // Plan 47 CB-46 (#2022): the entry returns where it was, and
                // the verb path's arm for an apply the engine rejects whole
                // speaks the engine's detail, never silence.
                history.RestoreCheckout();
                announce(new CanvasA11yEvent.CanvasActionFailed(
                    CanvasFailedAction.CanvasAction, FailureDetail.Of(refusal)));
                return;
            }
            history.CommitCheckout(
                new CanvasHistoryEntry(
                    snapshot.Entry.Name, result!.Inverse, result.NewContentHash),
                result.NewContentHash);
            if (!result.Indexed)
            {
                // The verb path's arm, checkout-shaped (codoki on
                // §E TE-11: a landed-but-unindexed apply must not
                // publish or speak against a stale index). The receipt
                // crossed; recovery is refresh-only.
                MarkUnpresented(operation);
                return;
            }
            CanvasRefreshOutcome refreshed;
            try
            {
                refreshed = RefreshAndPublish(operation);
            }
            catch (VaultException)
            {
                // Plan 47 CB-46: the verb path's arm (§G TG-3, IG-47),
                // checkout-shaped. A post-commit read that throws is a
                // refused refresh, and the write landed unpresented.
                MarkUnpresented(operation);
                refreshed = CanvasRefreshOutcome.Refused;
            }
            if (refreshed != CanvasRefreshOutcome.Installed
                && PresentFromDisk(operation, snapshot.Entry.Inverse) == CanvasRefreshOutcome.Installed)
            {
                // #2099: the verb path's recovery, checkout-shaped. Rows the
                // entry's own effect presented are its presentation, so the
                // history sentence speaks as after a refresh that installed.
                refreshed = CanvasRefreshOutcome.Installed;
            }
            if (refreshed == CanvasRefreshOutcome.Installed)
            {
                announce(new CanvasA11yEvent.CanvasHistoryApplied(
                    redo ? CanvasHistoryVerb.Redo : CanvasHistoryVerb.Undo,
                    snapshot.Entry.Name));
            }
        }
        finally
        {
            Release(operation);
        }
    }

    /// <summary>Plan 47 CB-46 (#1955, comment 7258737963, point 3): the
    /// gate's release, with the funnel letting go of the operation it
    /// admitted, and of the basis lease and completion it carries.</summary>
    private void Release(CanvasMutationOperation operation)
    {
        if (ReferenceEquals(_admittedOperation, operation))
        {
            _admittedOperation = null;
        }
        gate.Release(operation);
    }

    private void AnnounceHistoryBlocked(bool redo) =>
        announce(new CanvasA11yEvent.CanvasBlocked(
            redo
                ? new CanvasBlockedReason.RedoBlocked()
                : new CanvasBlockedReason.UndoBlocked()));

    /// <summary>§E TE-11c (E8a/E2): every refused admission SPEAKS its
    /// typed event — the never-silent table's funnel half. Stale is
    /// silent BY CONTRACT (E2: a displaced operation swallows — no
    /// announcement for a document that moved on), and a Busy repeat
    /// against the same hold stays quiet (the once-per-hold gate).</summary>
    private void AnnounceAdmission(CanvasMutationAdmission admission)
    {
        switch (admission)
        {
            case CanvasMutationAdmission.NotReady:
                announce(new CanvasA11yEvent.CanvasMutationRefused(
                    NotReadyReason(slot.Current)));
                break;
            case CanvasMutationAdmission.RecoveryPending:
                announce(new CanvasA11yEvent.CanvasMutationRefused(
                    CanvasMutationRefusal.RefreshPending));
                RequestOwedReload();
                break;
            case CanvasMutationAdmission.ConflictPending:
                announce(new CanvasA11yEvent.CanvasSaveConflict());
                break;
            case CanvasMutationAdmission.ModeHeld:
            case CanvasMutationAdmission.Busy:
                announce(new CanvasA11yEvent.CanvasBlocked(
                    new CanvasBlockedReason.ModeBusy()));
                break;
            default:
                break;
        }
    }

    /// <summary>The one NotReady → refusal-reason derivation, shared
    /// with the verbs' guard short-circuits so the guard and the
    /// ladder can never say different things: mac's exact table
    /// (canvasMutationRefusal), publication-shaped.</summary>
    internal static CanvasMutationRefusal NotReadyReason(CanvasPublication now) =>
        now.LoadState switch
        {
            CanvasLoadState.Loading => CanvasMutationRefusal.Opening,
            CanvasLoadState.ParseError => CanvasMutationRefusal.ReadOnly,
            CanvasLoadState.Ready when now.Loaded?.Population.IsEditable == false =>
                CanvasMutationRefusal.ReadOnly,
            CanvasLoadState.RetargetAbsent => CanvasMutationRefusal.RetargetFailed,
            _ => CanvasMutationRefusal.Unavailable,
        };

    private void Transact(
        CanvasMutationOperation operation,
        Func<ulong, CanvasAction?> prepare,
        string name,
        Func<CanvasA11yEvent>? confirm)
    {
        // §F TF-0: the terminal outcome, delivered to the operation's
        // completion (if any) in the finally — from THIS thread; the
        // consumer marshals itself. Defaults to the refused arm so an
        // early return reports honestly.
        CanvasOperationOutcome outcome = CanvasOperationOutcome.RefusedPrepare;
        try
        {
            CanvasApplyResult? result = null;
            CanvasAction? action = null;
            VaultException? refusal = null;
            bool ran = operation.Basis.Lease.Invoke(
                () => operation.IsCurrentAgainst(slot.Current),
                handle =>
                {
                    // Preparation under the SAME hold as the apply:
                    // nothing can move between the placement's answer
                    // and the write it feeds.
                    action = prepare(handle);
                    if (action is null)
                    {
                        return;
                    }
                    try
                    {
                        result = writes.Apply(handle, action);
                    }
                    catch (VaultException e)
                    {
                        refusal = e;
                        if (e is VaultException.WriteConflict)
                        {
                            // The pre-conflict snapshot AT refusal,
                            // gate held (IE-17): the in-memory canvas
                            // did not move.
                            _conflict = new CanvasConflictRecord(
                                operation, action, name,
                                failedBasis: history.AttachedBasis ?? string.Empty,
                                CanvasConflictHistoryPolicy.PushAndClearRedo,
                                writes.CurrentText(handle));
                        }
                    }
                });
            if (!ran)
            {
                // §G TG-3 (IG-49): the currency moved before the apply
                // — its own outcome, silent under frozen Stale semantics.
                outcome = CanvasOperationOutcome.DisplacedBeforeApply;
                return;
            }
            if (action is null)
            {
                return; // preparation refused: its own sentence spoke.
            }
            if (refusal is VaultException.WriteConflict)
            {
                outcome = CanvasOperationOutcome.Conflict;
                announce(new CanvasA11yEvent.CanvasSaveConflict());
                return;
            }
            if (refusal is VaultException.SavedButUnindexed unindexed)
            {
                // A landed write IS a commit (TE-0's boundary): record
                // it, then surface the refresh-only state. The inverse
                // is unknown on this arm — the entry carries the empty
                // action and quarantines the moment anything moves.
                history.PushAndClearRedo(
                    new CanvasHistoryEntry(
                        name, new CanvasAction(name, []), unindexed.newContentHash),
                    unindexed.newContentHash);
                outcome = CanvasOperationOutcome.Unindexed;
                MarkUnpresented(operation);
                return;
            }
            if (refusal is not null)
            {
                // §G TG-3 (IG-50): rejected whole by the engine — its own
                // outcome, and the FD-6 arm with the engine's DYNAMIC
                // detail, never silence.
                outcome = CanvasOperationOutcome.ApplyRefused;
                announce(new CanvasA11yEvent.CanvasActionFailed(
                    CanvasFailedAction.CanvasAction, FailureDetail.Of(refusal)));
                return;
            }

            var entry = new CanvasHistoryEntry(
                name, result!.Inverse, result.NewContentHash);
            if (!operation.IsCurrentAgainst(slot.Current))
            {
                // Displaced mid-apply (IE-5's receipt arm): retained
                // WITHOUT rebasing — the live basis belongs to the
                // displacing reload, so the entry lands quarantined
                // rather than offered against a document it does not
                // describe. No publish, no effects.
                history.PushRetained(entry);
                outcome = CanvasOperationOutcome.Displaced;
                return;
            }

            // E3: the entry is recorded before anything fallible.
            history.PushAndClearRedo(entry, result.NewContentHash);
            if (!result.Indexed)
            {
                outcome = CanvasOperationOutcome.Unindexed;
                MarkUnpresented(operation);
                return;
            }
            CanvasRefreshOutcome refreshed = CanvasRefreshOutcome.Refused;
            // WB-13 (#1260): the receipt rides the publication this refresh
            // installs — set BEFORE the install, so whichever dispatcher
            // apply first sees the new rows carries it, and withdrawn when
            // nothing was installed, whatever ended the refresh.
            Volatile.Write(ref _publishingReceipt, operation.Receipt);
            try
            {
                refreshed = RefreshAndPublish(operation);
            }
            catch (VaultException)
            {
                // §G TG-3 (IG-47): a post-commit read that throws is a
                // refused refresh — the write landed unpresented.
                refreshed = CanvasRefreshOutcome.Refused;
            }
            finally
            {
                if (refreshed != CanvasRefreshOutcome.Installed)
                {
                    _ = Interlocked.CompareExchange(ref _publishingReceipt, null, operation.Receipt);
                }
            }
            if (refreshed == CanvasRefreshOutcome.Refused)
            {
                // §G TG-3 (IG-47): RefreshRefused retains the recovery
                // receipt exactly as Unindexed does — the write LANDED.
                MarkUnpresented(operation);
            }
            if (refreshed != CanvasRefreshOutcome.Installed)
            {
                // #2099: the commit is presented from disk once, refresh
                // only. A refresh that failed before its target check (the
                // Refused arm) never tried the change's own presentation, so
                // the recovery's rows carry the receipt as the refresh's
                // would have: the outline returns the keys after them, a
                // Delete's under an open palette too. A missed target
                // carries none.
                bool carries = refreshed == CanvasRefreshOutcome.Refused;
                if (carries)
                {
                    Volatile.Write(ref _publishingReceipt, operation.Receipt);
                }
                CanvasRefreshOutcome presented = CanvasRefreshOutcome.Refused;
                try
                {
                    presented = PresentFromDisk(operation, action);
                }
                finally
                {
                    if (carries && presented != CanvasRefreshOutcome.Installed)
                    {
                        _ = Interlocked.CompareExchange(ref _publishingReceipt, null, operation.Receipt);
                    }
                }
                if (presented == CanvasRefreshOutcome.Installed)
                {
                    refreshed = CanvasRefreshOutcome.Installed;
                }
            }
            outcome = refreshed == CanvasRefreshOutcome.Installed
                ? CanvasOperationOutcome.Installed
                : CanvasOperationOutcome.RefreshRefused;
            if (outcome == CanvasOperationOutcome.Installed
                && confirm is not null)
            {
                // The verb's confirmation (t0 §1.3), spoken only for
                // a commit whose presentation INSTALLED — a refused
                // or displaced publish has nothing true to confirm.
                announce(confirm());
            }
        }
        finally
        {
            Release(operation);
            operation.Completion?.Invoke(outcome);
        }
    }

    private void MarkUnpresented(CanvasMutationOperation operation)
    {
        // §G TG-3 (IG-46): the operation IS the retained receipt — it
        // carries the mark effect, the captured epochs and the
        // once-only flag; the publication keeps the identity. Held
        // until presented, replaced, or dropped with the record.
        _unpresented = operation;
        _ = slot.Publish(s =>
            s.Retired ? null : s.WithCommittedUnpresented(operation.Id));
    }

    private CanvasMutationOperation? _unpresented;

    private CanvasOperationCompletion? _publishingReceipt;

    /// <summary>WB-13 (#1260): the receipt of the operation whose refresh
    /// installed the rows being published, taken once — the document's
    /// outline publication hands it to the outline.</summary>
    internal CanvasOperationCompletion? TakePublishedReceipt() =>
        Interlocked.Exchange(ref _publishingReceipt, null);

    /// <summary>§G TG-3 (IG-46): the retained committed-unpresented
    /// receipt, or null — the operation whose identity the publication
    /// names, with its mark effect unapplied until a refresh presents
    /// it.</summary>
    internal CanvasMutationOperation? UnpresentedReceiptForTests =>
        slot.Current.CommittedUnpresented is { } id
            && _unpresented is { } held
            && ReferenceEquals(held.Id, id)
            ? held
            : null;

    /// <param name="presents">The commit the recovery presents (#2099), or
    /// null for the commit's own refresh.</param>
    /// <param name="applied">The recovery's action (#2099): rows in which a
    /// node it removed still resolves do not show the change, and count as
    /// rows that lack the effect's required target.</param>
    private CanvasRefreshOutcome RefreshAndPublish(
        CanvasMutationOperation operation,
        CanvasOperationId? presents = null,
        CanvasAction? applied = null)
    {
        // Through the WALLED machinery (the model census's catch): the
        // pipeline mints the population and the transfer republishes,
        // which is also where an active filter needle reseeds instead
        // of silently unfiltering — the logic the first cut lost by
        // publishing around the wall.
        // Plan 47 CB-37 (Codex round 1, I1): a selection the reader made
        // after the gesture, while this refresh ran, stands over the effect
        // the verb declared: a clear no longer erases it and a created card
        // no longer takes the seat from it. Told by the intent's revision,
        // so a return to the gesture's own selection counts as a choice
        // (the lead's ruling on Codex round 2). Known only for the operation
        // this funnel admitted last; any other keeps the declared effect.
        bool admittedHere = ReferenceEquals(_admittedOperation, operation);
        long atGesture = _admittedRevision;
        CanvasRefreshOutcome outcome = pipeline.RefreshAfterMutation(
            operation.Basis.Lease,
            history.AttachedBasis ?? string.Empty,
            population => HoldsADeletedCard(applied, population) || CanvasEffectPlan.ResolveSelection(
                operation.Effect,
                population,
                null,
                operation.CreatedId).IsRequiredTargetMissing,
            // Plan 47 CB-37 (#1724): the seat is a function of the intent
            // the publish replaces, called inside it as the marks below are;
            // the funnel never reads the slot's intent itself.
            (population, snapshot) => admittedHere && snapshot.SelectedIntentRevision != atGesture
                ? population.Resolve(snapshot.SelectedIntent)
                : CanvasEffectPlan.ResolveSelection(
                    operation.Effect,
                    population,
                    snapshot.SelectedIntent,
                    operation.CreatedId).SeatValue,
            // §G TG-3 (GD-7): the mark effect rides the same publication
            // as the rows, applied ONCE per operation.
            operation.MarkEffect == CanvasMarkEffect.Keep || operation.MarkEffectApplied
                ? null
                : snapshot => CanvasMarkEffectPlan.ResolveMarks(
                    operation.MarkEffect,
                    operation.CapturedMarks,
                    snapshot.MarkedIntent,
                    snapshot.MarkEpochs),
            presents);
        if (outcome == CanvasRefreshOutcome.Installed
            && operation.MarkEffect != CanvasMarkEffect.Keep)
        {
            operation.MarkEffectApplied = true;
        }
        if (outcome == CanvasRefreshOutcome.RequiredTargetMissing)
        {
            MarkUnpresented(operation);
        }
        return outcome;
    }

    /// <summary>#2099: the refresh-only recovery (IE-10). A commit whose
    /// refresh missed (the read failed, or its rows lacked the effect's
    /// required target) is presented from disk once, under the gate the
    /// transaction holds. The canvas is read again. Rows that show the change
    /// (they hold the effect's required target, and no node the action
    /// removed still resolves in them) are its own presentation: they are
    /// published with the effect's seat, CB-37's revision rule included, the
    /// mark effect applied once and the committed-unpresented state cleared
    /// in the same publication, and the answer is Installed, so the verb
    /// confirms as after a refresh that installed and later writes are
    /// admitted again. Rows that do not show it publish nothing and keep the
    /// state (RequiredTargetMissing): the next write speaks the RefreshPending
    /// refusal and requests one reload for this commit. A read that fails
    /// again also keeps the state (Refused).</summary>
    private CanvasRefreshOutcome PresentFromDisk(
        CanvasMutationOperation operation, CanvasAction applied)
    {
        if (!ReferenceEquals(slot.Current.CommittedUnpresented, operation.Id))
        {
            return CanvasRefreshOutcome.Refused;
        }
        CanvasRefreshOutcome presented;
        try
        {
            presented = RefreshAndPublish(operation, operation.Id, applied);
        }
        catch (VaultException)
        {
            // The read failed again: the fail-safe stands.
            return CanvasRefreshOutcome.Refused;
        }
        if (presented == CanvasRefreshOutcome.Installed
            && ReferenceEquals(_unpresented, operation))
        {
            _unpresented = null;
        }
        if (presented == CanvasRefreshOutcome.RequiredTargetMissing)
        {
            Volatile.Write(ref _reloadOwed, operation.Id);
        }
        return presented;
    }

    /// <summary>#2099: the commit whose recovery read rows that did not show
    /// it, owed one reload. When the mark clears by another route (an
    /// accepted rescan reload), the id left here is stale: the identity check
    /// in <see cref="RequestOwedReload"/> discards it, and the next miss
    /// overwrites it.</summary>
    private CanvasOperationId? _reloadOwed;

    /// <summary>#2099: the reload a recovery owes, requested by the first
    /// RefreshPending refusal while its commit is still unpresented, and
    /// taken once. The take is a defence: a reload that fails leaves the
    /// publication not Ready, so admission answers NotReady before this arm
    /// and no second request arises. An accepted reload reads the file afresh
    /// and its acceptance clears the state; one that fails or is superseded
    /// clears nothing. The request is published here, as a load's is, and
    /// delivered on the run seam. Unlike Load(), it projects no Loading
    /// state: the surface stays as it was until the posted apply, which
    /// projects the result as any reload's does and speaks only what any
    /// reload's apply speaks.</summary>
    private void RequestOwedReload()
    {
        CanvasOperationId? owed = Interlocked.Exchange(ref _reloadOwed, null);
        if (owed is null || !ReferenceEquals(slot.Current.CommittedUnpresented, owed)
            || pipeline.Request() is not { } request)
        {
            return;
        }
        run(() => _ = pipeline.Deliver(request));
    }

    /// <summary>#2099, the recovery only: whether a node the action removed
    /// still resolves in the rows read, so they do not show the change (an
    /// outside edit put it back before the read). Core removes a deleted
    /// card and an ungrouped group by the same arm, so both count. The rows
    /// hold nodes only, so a removed connection is not checked.</summary>
    private static bool HoldsADeletedCard(CanvasAction? applied, CanvasPopulation population) =>
        applied is not null
        && applied.Ops.Any(op => op switch
        {
            CanvasOp.DeleteNode deleted => population.Resolve(deleted.Id) is not null,
            CanvasOp.Ungroup ungrouped => population.Resolve(ungrouped.Id) is not null,
            _ => false,
        });
}

/// <summary>The mutation refresh's typed answer (§E TE-5a).</summary>
internal enum CanvasRefreshOutcome
{
    Installed,
    RequiredTargetMissing,
    Refused,
}
