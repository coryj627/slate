// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>
/// The host side of core's typed create outcome (#1123). Every create
/// funnel — the sidebar's untitled note and folder note, duplicate, the
/// history Restore As…, the template flow — calls
/// <c>CreateExclusiveReporting</c> and finishes its flow against the
/// LANDED file on a post-publish failure: the bytes are real and readable
/// (core serves reads from disk), the index catches up on the next scan,
/// and the one thing a host must never do is retry under another name.
/// </summary>
internal static class CreateOutcomes
{
    /// <summary>The post-publish caveat, core's CreatePublishedUnindexed
    /// rendered (#1140, D9) — spoken after the ordinary "created"
    /// sentence, never instead of it, because the create DID happen.</summary>
    /// <param name="name">The created file's LEAF, as the user sees it —
    /// never a vault-relative path (every caller passes one;
    /// <c>EveryFunnelPassesALeafNameToTheCaveat</c>). Non-null.</param>
    /// <param name="reason">The <c>PublishedUnindexed</c> arm's
    /// <c>ErrorMessage</c>; core closes it as a sentence once (plan 47 CB-14,
    /// #1395) and renders an empty or blank one without the colon.
    /// Non-null.</param>
    internal static string PublishedUnindexedCaveat(string name, string reason) =>
        SlateUniffiMethods.A11yRender(PublishedUnindexedEvent(name, reason)).Text;

    /// <summary>The post-publish caveat as core's event, unrendered: what
    /// <see cref="PublishedUnindexedCaveat"/> renders and what
    /// <see cref="CreateReportingEvent"/> and
    /// <see cref="RecoverReportingEvent"/> return (plan 47 PR 46-62,
    /// #2238).</summary>
    private static A11yEvent PublishedUnindexedEvent(string name, string reason) =>
        new A11yEvent.CreatePublishedUnindexed(Name: name, Reason: reason);

    /// <summary>Runs a create and separates the two landed arms from the
    /// refusal: returns the landed path's caveat (null when committed);
    /// a refusal throws its <see cref="VaultException"/> as before, so
    /// the typed <c>DestinationExists</c> advance signal keeps working.
    /// <paramref name="displayName"/> is the LEAF the user sees — every
    /// funnel passes a file name, never a vault-relative path, so the
    /// caveat reads the same wherever it comes from.</summary>
    internal static string? CreateReporting(
        VaultSession session, string path, string content, string displayName) =>
        CreateReportingEvent(session, path, content, displayName) is { } caveat
            ? SlateUniffiMethods.A11yRender(caveat).Text
            : null;

    /// <summary><see cref="CreateReporting"/> with the caveat as core's
    /// <c>CreatePublishedUnindexed</c> event rather than its text, for a
    /// funnel that speaks it through the announcer after its own success
    /// line (plan 47 PR 46-62: the history Restore As). Null when the create
    /// committed; a refusal throws as it does there.</summary>
    internal static A11yEvent? CreateReportingEvent(
        VaultSession session, string path, string content, string displayName)
    {
        CreateExclusiveOutcome outcome = session.CreateExclusiveReporting(path, content);
        return outcome switch
        {
            CreateExclusiveOutcome.Committed => null,
            CreateExclusiveOutcome.PublishedUnindexed published =>
                PublishedUnindexedEvent(displayName, published.ErrorMessage),
            _ => throw new InvalidOperationException(
                $"unknown create outcome {outcome.GetType().Name}"),
        };
    }

    /// <summary>Core's caveat for a deleted file's recovery that landed
    /// unindexed (#2238), as <see cref="CreateReportingEvent"/> returns one
    /// for a create: null when the recovery committed. A pure mapping, so
    /// the recovery's own core call stays in the lambda that runs it.
    /// <paramref name="displayName"/> is the LEAF the user sees.</summary>
    internal static A11yEvent? RecoverReportingEvent(RecoverDeletedOutcome outcome, string displayName) =>
        outcome switch
        {
            RecoverDeletedOutcome.Committed => null,
            RecoverDeletedOutcome.PublishedUnindexed published =>
                PublishedUnindexedEvent(displayName, published.ErrorMessage),
            _ => throw new InvalidOperationException(
                $"unknown recover outcome {outcome.GetType().Name}"),
        };
}
