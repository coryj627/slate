// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

import Foundation

/// The host side of core's typed create outcome (#1123, #1140): the mac
/// twin of Windows' `CreateOutcomes.CreateReporting`. The note-create
/// funnels (the untitled note, the folder note, Duplicate, the template
/// flow, the history Restore As…) call `createExclusiveReporting` through
/// it and finish their flow against the LANDED file on a post-publish
/// failure: the bytes are real and readable (core serves reads from
/// disk), the index catches up on the next scan, and the one thing a host
/// must never do is retry under another name.
extension AppState {
    /// Run a create and separate the two landed arms from the refusal.
    /// Returns the landed arm's caveat — core's CreatePublishedUnindexed
    /// event, which the funnel speaks right after its own created sentence
    /// and through the same channel — or nil when the create committed. A
    /// refusal rethrows its `VaultError` unchanged, so `DestinationExists`
    /// keeps driving the auto-suffix and the name sheet. `displayName` is
    /// the LEAF the user sees, never a vault-relative path, so the caveat
    /// reads the same wherever it comes from.
    nonisolated static func createReporting(
        session: VaultSession, path: String, content: String, displayName: String
    ) throws -> A11yEvent? {
        try createReportingLanding(
            session: session, path: path, content: content, displayName: displayName
        ).caveat
    }

    /// What a create that landed leaves behind: the content hash of its
    /// bytes, from either landed arm, and the caveat `createReporting`
    /// returns. A save that is a create (#1147, contract 32 I8) adopts the
    /// hash, so its next save is a compare-and-swap on exactly those bytes.
    struct CreateLanding {
        let contentHash: String
        /// Plan 43 PR 29: the created file's identity, from the same landing.
        let fileIdentity: String?
        let caveat: A11yEvent?
    }

    /// `createReporting` with the landed hash kept. A refusal rethrows its
    /// `VaultError` unchanged, as `createReporting`'s does.
    nonisolated static func createReportingLanding(
        session: VaultSession, path: String, content: String, displayName: String
    ) throws -> CreateLanding {
        switch try session.createExclusiveReporting(path: path, content: content) {
        case .committed(let report):
            return CreateLanding(
                contentHash: report.newContentHash, fileIdentity: report.fileIdentity,
                caveat: nil)
        case .publishedUnindexed(_, let contentHash, let fileIdentity, let errorMessage):
            return CreateLanding(
                contentHash: contentHash,
                fileIdentity: fileIdentity,
                caveat: publishedUnindexedCaveat(name: displayName, reason: errorMessage))
        }
    }

    /// A deleted file's recovery's caveat (#2238): core's
    /// CreatePublishedUnindexed event when the recovered bytes landed and
    /// the index step failed, or nil when the recovery committed. The
    /// recovery happened either way, so the funnel speaks its restored
    /// sentence first. `displayName` is the LEAF the user sees.
    nonisolated static func recoverReporting(
        _ outcome: RecoverDeletedOutcome, displayName: String
    ) -> A11yEvent? {
        switch outcome {
        case .committed:
            return nil
        case .publishedUnindexed(_, _, _, let errorMessage):
            return publishedUnindexedCaveat(name: displayName, reason: errorMessage)
        }
    }

    /// The landed-but-unindexed caveat itself: the one construction the
    /// create and the recovery funnels share, the twin of Windows'
    /// `CreateOutcomes.PublishedUnindexedEvent`.
    nonisolated static func publishedUnindexedCaveat(name: String, reason: String) -> A11yEvent {
        .createPublishedUnindexed(name: name, reason: reason)
    }

    /// A structural create's caveat, spoken on the channel its created
    /// sentence used (`postMutationAnnouncement(_:)` with a message) and
    /// recorded the same way, so it follows that sentence in order and the
    /// verbatim-string facts see both. Core owns the words and the
    /// priority; this only routes the event.
    func postMutationAnnouncement(_ event: A11yEvent) {
        recordMutationAnnouncement(a11yRender(event: event).text)
        postAccessibilityAnnouncement(event)
    }
}
