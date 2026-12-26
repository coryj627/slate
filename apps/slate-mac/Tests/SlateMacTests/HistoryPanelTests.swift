// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

import AppKit
import SwiftUI
import XCTest

@testable import SlateMac

/// O-5 (#543) — the History leaf's AppState plumbing and the panel's
/// pure helpers, following the M-3 pattern: a REAL `VaultSession` on a
/// temp vault through the real funnel, with the announcement seam
/// faked (`RecordingAnnouncer`).
@MainActor
final class HistoryPanelTests: XCTestCase {
    final class RecordingAnnouncer: AnnouncementPosting, @unchecked Sendable {
        var posts: [(message: String, priority: AnnouncementPriority)] = []
        func post(_ message: String, priority: AnnouncementPriority) {
            posts.append((message, priority))
        }
    }

    private var tempDirs: [URL] = []

    override func tearDown() {
        for dir in tempDirs {
            try? FileManager.default.removeItem(at: dir)
        }
        tempDirs = []
        super.tearDown()
    }

    private func makeAppState(announcer: AnnouncementPosting) -> AppState {
        AppState(
            recentsStore: nil,
            externalOpener: { _ in true },
            preferencesStore: PreferencesStore(
                defaults: UserDefaults(suiteName: UUID().uuidString)!),
            announcer: announcer
        )
    }

    /// Seed a temp vault, open it, and wait for the initial scan.
    private func openVault(
        announcer: AnnouncementPosting,
        plant: (URL) throws -> Void = { _ in }
    ) async throws -> (AppState, URL) {
        let dir = FileManager.default.temporaryDirectory
            .appendingPathComponent("history-tests-\(UUID().uuidString)")
        try FileManager.default.createDirectory(
            at: dir, withIntermediateDirectories: true)
        tempDirs.append(dir)
        try plant(dir)
        let state = makeAppState(announcer: announcer)
        state.openVault(at: dir)
        await state.scanTask?.value
        return (state, dir)
    }

    private func write(_ text: String, to dir: URL, name: String) throws {
        try text.write(
            to: dir.appendingPathComponent(name), atomically: true,
            encoding: .utf8)
    }

    // MARK: - Funnel ordering (g3)

    /// Pref ON: `changes_since_last_open` runs BEFORE `mark_opened` on
    /// note open. The order is observable with a real session: after
    /// an edit, a reopen must report `.diff` — the inverted order
    /// would mark first and report `.unchanged` (the lie the Rust side
    /// pins from below).
    func testSinceOpenFunnelComputesBeforeMarking() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer) {
            try self.write("v1\n", to: $0, name: "n.md")
        }
        state.setHistoryShowChangesSinceOpen(true)
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        _ = try session.saveText(path: "n.md", contents: "v1\n", expectedContentHash: nil)

        // Select through the real funnel — the FIRST open. With the
        // pref on it computes (no baseline yet) and then marks.
        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value
        XCTAssertEqual(state.sinceOpenChanges, .noBaseline)

        // Reopen without edits: Unchanged (the funnel's mark landed).
        await state.loadHistoryForCurrentNote(path: "n.md")
        XCTAssertEqual(state.sinceOpenChanges, .unchanged)

        // Edit, then reopen: MUST be .diff — mark-first would report
        // .unchanged and never surface the change.
        _ = try session.saveText(
            path: "n.md", contents: "v1\nv2 added\n", expectedContentHash: nil)
        await state.loadHistoryForCurrentNote(path: "n.md")
        guard case .diff(let diff) = state.sinceOpenChanges else {
            return XCTFail(
                "expected .diff, got \(String(describing: state.sinceOpenChanges))"
            )
        }
        XCTAssertFalse(diff.operations.isEmpty)

        // And the very next open is Unchanged again (mark moved).
        await state.loadHistoryForCurrentNote(path: "n.md")
        XCTAssertEqual(state.sinceOpenChanges, .unchanged)
    }

    /// Pref OFF: neither call happens — no verdict AND no baseline
    /// write. Observable: turning the pref on later reports
    /// `.noBaseline` (a mark written while off would report
    /// `.unchanged`/`.diff`).
    func testSinceOpenPrefOffMakesNoCallsAtAll() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer) {
            try self.write("v1\n", to: $0, name: "n.md")
        }
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        _ = try session.saveText(path: "n.md", contents: "v1\n", expectedContentHash: nil)

        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value

        XCTAssertFalse(state.historyShowChangesSinceOpen, "default off")
        await state.loadHistoryForCurrentNote(path: "n.md")
        XCTAssertNil(state.sinceOpenChanges, "no verdict published while off")

        state.setHistoryShowChangesSinceOpen(true)
        await state.loadHistoryForCurrentNote(path: "n.md")
        XCTAssertEqual(
            state.sinceOpenChanges, .noBaseline,
            "a mark written while the pref was off would have reported Unchanged"
        )
    }

    /// Adversarial round 1 High: a STALE history load (the user
    /// navigated away while it was in flight) must neither publish its
    /// verdict NOR move the note's baseline. The load is parked
    /// deterministically inside the race window (post-compute,
    /// pre-guard) on the `historyPublishGate` seam; the selection
    /// switch completes fully; then the stale load is released. If it
    /// had marked, the later genuine reopen would report `.unchanged`
    /// and the user's changes would be swallowed.
    func testStaleHistoryLoadNeitherPublishesNorMarks() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer) {
            try self.write("v1\n", to: $0, name: "n.md")
            try self.write("other\n", to: $0, name: "m.md")
        }
        state.setHistoryShowChangesSinceOpen(true)
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        _ = try session.saveText(path: "n.md", contents: "v1\n", expectedContentHash: nil)

        // Genuine first open of n.md: computes (.noBaseline) + marks.
        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value
        XCTAssertEqual(state.sinceOpenChanges, .noBaseline)

        // Edit the note so an honest future reopen must report .diff.
        _ = try session.saveText(
            path: "n.md", contents: "v1\nv2 added\n", expectedContentHash: nil)

        // Park the NEXT load for n.md inside the race window.
        let entered = expectation(description: "stale load parked in the race window")
        let (gateStream, release) = AsyncStream.makeStream(of: Void.self)
        state.historyPublishGate = {
            entered.fulfill()
            for await _ in gateStream {}
        }
        let staleLoad = Task { await state.loadHistoryForCurrentNote(path: "n.md") }
        await fulfillment(of: [entered], timeout: 10)
        state.historyPublishGate = nil

        // Navigate away while the stale load is suspended; m.md's own
        // funnel completes (bumping the seq).
        state.selectedFilePath = "m.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value
        let verdictOnM = state.sinceOpenChanges

        // Release the stale load: it must change NOTHING.
        release.finish()
        await staleLoad.value
        XCTAssertEqual(state.sinceOpenChanges, verdictOnM, "stale publish blocked")

        // The honest reopen of n.md reports .diff — proof the stale
        // load never marked (a stale mark would make this .unchanged).
        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value
        guard case .diff = state.sinceOpenChanges else {
            return XCTFail(
                "stale load moved the baseline: \(String(describing: state.sinceOpenChanges))"
            )
        }
    }

    // MARK: - Version list

    func testVersionListLoadsFiltersAndPages() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer) {
            try self.write("v0\n", to: $0, name: "n.md")
        }
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        var contents = "v0\n"
        var hash: String? = nil
        for i in 1...3 {
            contents += "line \(i)\n"
            hash = try session.saveText(
                path: "n.md", contents: contents, expectedContentHash: hash
            ).newContentHash
        }
        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value
        await state.loadHistoryForCurrentNote(path: "n.md")
        XCTAssertEqual(state.historyVersions.count, 3)
        XCTAssertEqual(state.historyTotalFiltered, 3)
        XCTAssertNil(state.historyLoadError)
        // Newest first; position identity.
        XCTAssertEqual(state.historyVersions.first?.positionFromTail, 0)
        XCTAssertFalse(state.historyVersions[0].audioFragment.isEmpty)

        // Markers: a rename appends a PathChanged marker. It reaches
        // the published list (tests/CLI want the full ledger) and the
        // panel's default filter hides it; the toggle reveals it.
        try session.renameFile(path: "n.md", newName: "renamed.md")
        state.selectedFilePath = "renamed.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value
        let markers = state.historyVersions.filter(\.isMarker)
        XCTAssertEqual(markers.count, 1, "the rename marker is in the ledger")
        let hidden = HistoryPanel.visible(state.historyVersions, showMarkers: false)
        XCTAssertTrue(hidden.allSatisfy { !$0.isMarker }, "hidden by default")
        let shown = HistoryPanel.visible(state.historyVersions, showMarkers: true)
        XCTAssertEqual(shown.count, hidden.count + 1, "toggle reveals it")
    }

    func testShowOlderVersionsPagesThroughTheCursor() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer) {
            try self.write("v0\n", to: $0, name: "n.md")
        }
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        var contents = "v0\n"
        var hash: String? = nil
        for i in 1...55 {
            contents += "line \(i)\n"
            hash = try session.saveText(
                path: "n.md", contents: contents, expectedContentHash: hash
            ).newContentHash
        }
        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value
        XCTAssertEqual(state.historyVersions.count, 50, "first page")
        XCTAssertNotNil(state.historyNextCursor)
        XCTAssertEqual(state.historyTotalFiltered, 55)

        await state.loadOlderVersions()
        XCTAssertEqual(state.historyVersions.count, 55, "second page appended")
        XCTAssertNil(state.historyNextCursor, "no more pages")
        // Position identity stays contiguous across pages.
        XCTAssertEqual(
            state.historyVersions.map(\.positionFromTail),
            (0..<55).map(UInt32.init))
    }

    func testDirtyBufferRestoreRoutesToConflictBeforeTouchingDisk() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer) {
            try self.write("original\n", to: $0, name: "n.md")
        }
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        let r0 = try session.saveText(
            path: "n.md", contents: "original\n", expectedContentHash: nil)

        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value

        // Dirty the buffer through the editor's real entry point.
        state.updateEditorText("unsaved edits\n")
        XCTAssertTrue(state.hasUnsavedChanges)

        state.requestRestore(
            versionHash: r0.newContentHash, formattedDate: "test date")
        guard let request = state.historyRestoreRequest else {
            return XCTFail("staging failed")
        }
        state.historyRestoreRequest = nil
        await state.performRestore(request)

        XCTAssertNotNil(
            state.currentSaveConflict,
            "dirty buffer routes to the conflict flow BEFORE any write")
        XCTAssertEqual(
            state.currentSaveConflict?.attemptedContents, "unsaved edits\n",
            "keep-mine preserves MY buffer, not the disk body")
        XCTAssertEqual(
            try session.readText(path: "n.md"), "original\n",
            "nothing was written")
    }

    // MARK: - Restore flow

    func testRestoreRevertsContentAnnouncesAndBumpsFocusToken() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer) {
            try self.write("original\n", to: $0, name: "n.md")
        }
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        let r0 = try session.saveText(
            path: "n.md", contents: "original\n", expectedContentHash: nil)
        _ = try session.saveText(
            path: "n.md", contents: "changed\n",
            expectedContentHash: r0.newContentHash)

        // Select the note through the real funnel so the restore's
        // hash handoff uses the loaded document hash.
        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value
        let focusBefore = state.historyFocusHeadToken
        state.requestRestore(
            versionHash: r0.newContentHash, formattedDate: "test date")
        guard let request = state.historyRestoreRequest else {
            return XCTFail("staging failed")
        }
        state.historyRestoreRequest = nil
        await state.performRestore(request)

        XCTAssertNil(state.historyAlert)
        XCTAssertEqual(try session.readText(path: "n.md"), "original\n")
        XCTAssertTrue(
            announcer.posts.contains {
                $0.message == "Restored version from test date."
                    && $0.priority == .high
            },
            "posts: \(announcer.posts)"
        )
        XCTAssertEqual(state.historyFocusHeadToken, focusBefore + 1)
        // The restored state is itself a new version at the head.
        XCTAssertEqual(state.historyVersions.first?.positionFromTail, 0)
    }

    func testRestoreConflictRoutesToTheSaveConflictFlow() async throws {
        let announcer = RecordingAnnouncer()
        let (state, dir) = try await openVault(announcer: announcer) {
            try self.write("original\n", to: $0, name: "n.md")
        }
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        let r0 = try session.saveText(
            path: "n.md", contents: "original\n", expectedContentHash: nil)

        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value

        // External change AFTER the document loaded: the restore's
        // compare-and-swap must fail and route to the conflict alert.
        try write("external overwrite\n", to: dir, name: "n.md")

        state.requestRestore(
            versionHash: r0.newContentHash, formattedDate: "test date")
        guard let request = state.historyRestoreRequest else {
            return XCTFail("staging failed")
        }
        state.historyRestoreRequest = nil
        await state.performRestore(request)

        XCTAssertNotNil(state.currentSaveConflict, "WriteConflict routes to the standard flow")
        XCTAssertNil(state.historyAlert)
        XCTAssertEqual(
            try session.readText(path: "n.md"), "external overwrite\n",
            "nothing was written")
    }

    /// A restore that fails on damaged history must alert and write
    /// NOTHING. (The byte-flip tears an entry frame, so the reader's
    /// clean-prefix rule drops it and restore fails typed — the
    /// HistoryUnavailable-specific mapping is pinned by the Rust
    /// suite end-to-end and by copy inspection below.)
    func testRestoreFailureOnDamagedHistoryAlertsAndWritesNothing() async throws {
        let announcer = RecordingAnnouncer()
        let (state, dir) = try await openVault(announcer: announcer) {
            try self.write("original\n", to: $0, name: "n.md")
        }
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        let r0 = try session.saveText(
            path: "n.md", contents: "original\n", expectedContentHash: nil)
        _ = try session.saveText(
            path: "n.md", contents: "changed\n",
            expectedContentHash: r0.newContentHash)

        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value

        // Corrupt the op log's entry bytes so reconstruction can't
        // verify — restore must alert and write NOTHING.
        let oplogDir = dir.appendingPathComponent(".slate/oplog")
        let logs = try FileManager.default.contentsOfDirectory(
            at: oplogDir, includingPropertiesForKeys: nil)
        XCTAssertFalse(logs.isEmpty)
        for log in logs where log.pathExtension == "oplog" {
            var data = try Data(contentsOf: log)
            // Flip bytes mid-file (inside the first entry's payload).
            let index = min(64, data.count - 1)
            data[index] ^= 0xFF
            data[index + 1] ^= 0xFF
            try data.write(to: log)
        }

        state.requestRestore(
            versionHash: r0.newContentHash, formattedDate: "test date")
        guard let request = state.historyRestoreRequest else {
            return XCTFail("staging failed")
        }
        state.historyRestoreRequest = nil
        await state.performRestore(request)

        XCTAssertNotNil(state.historyAlert, "damage surfaces as an alert")
        XCTAssertEqual(
            try session.readText(path: "n.md"), "changed\n", "nothing written")
    }

    /// Round 2 High: a restore staged on note A and confirmed after
    /// the user switched to note B must do NOTHING — never associate
    /// A's captured state with B, never write either file.
    func testRestoreStagedThenNoteSwitchedIsDropped() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer) {
            try self.write("original a\n", to: $0, name: "a.md")
            try self.write("original b\n", to: $0, name: "b.md")
        }
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        let r0 = try session.saveText(
            path: "a.md", contents: "original a\n", expectedContentHash: nil)
        _ = try session.saveText(
            path: "a.md", contents: "changed a\n",
            expectedContentHash: r0.newContentHash)

        state.selectedFilePath = "a.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value

        state.requestRestore(
            versionHash: r0.newContentHash, formattedDate: "test date")
        guard let request = state.historyRestoreRequest else {
            return XCTFail("staging failed")
        }
        state.historyRestoreRequest = nil

        // The user moves on before confirming.
        state.selectedFilePath = "b.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value

        await state.performRestore(request)
        XCTAssertNil(state.historyAlert)
        XCTAssertNil(state.currentSaveConflict)
        XCTAssertEqual(try session.readText(path: "a.md"), "changed a\n")
        XCTAssertEqual(try session.readText(path: "b.md"), "original b\n")
        XCTAssertTrue(
            announcer.posts.allSatisfy { !$0.message.contains("Restored") },
            "no restore announcement for a dropped request")
    }

    // MARK: - Deleted segment

    func testDeletedListRecoveryAndCollisionAlert() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer)
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        _ = try session.saveText(
            path: "gone.md", contents: "recover me\n", expectedContentHash: nil)
        try session.deleteFile(path: "gone.md")
        // Remnants surface at the scan reconcile.
        _ = try session.scanInitial(cancel: CancelToken())

        await state.loadDeletedFiles()
        XCTAssertEqual(state.deletedFiles.map(\.path), ["gone.md"])
        XCTAssertTrue(state.deletedFiles[0].recoverable)

        await state.recoverDeleted(path: "gone.md")
        XCTAssertTrue(
            announcer.posts.contains {
                $0.message == "Restored gone.md." && $0.priority == .high
            },
            "posts: \(announcer.posts)")
        XCTAssertEqual(try session.readText(path: "gone.md"), "recover me\n")
        XCTAssertTrue(state.deletedFiles.isEmpty, "list refreshed")

        // Collision: delete again, recreate at the path, then recover —
        // since #795 the collision raises the Restore As… prompt
        // instead of a dead-end alert.
        try session.deleteFile(path: "gone.md")
        _ = try session.scanInitial(cancel: CancelToken())
        _ = try session.saveText(
            path: "gone.md", contents: "squatter\n", expectedContentHash: nil)
        await state.recoverDeleted(path: "gone.md")
        XCTAssertEqual(
            state.historyRestoreAsPrompt?.source, .deletedFile(path: "gone.md"))
        XCTAssertEqual(
            state.historyRestoreAsPrompt?.suggestedPath, "gone (restored).md")
        XCTAssertEqual(
            try session.readText(path: "gone.md"), "squatter\n", "nothing written")
    }

    // MARK: - Compaction-error channel

    func testCompactionFailureAlertsOncePerPath() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer)

        state.handleVaultEvent(
            code: .compactionFailed, path: "a.md", message: "exact core copy")
        XCTAssertEqual(state.compactionFailure?.message, "exact core copy")

        state.compactionFailure = nil
        state.handleVaultEvent(
            code: .compactionFailed, path: "a.md", message: "exact core copy")
        XCTAssertNil(state.compactionFailure, "one alert per (path, session)")

        state.handleVaultEvent(
            code: .compactionFailed, path: "b.md", message: "other file")
        XCTAssertEqual(
            state.compactionFailure?.path, "b.md", "a new path re-alerts")
    }

    /// #881: once the user presses "Don't Show Again", a compaction failure
    /// no longer raises the app-modal alert — but it is NOT silenced. The
    /// core's verbatim message still reaches the polite AX channel, honoring
    /// o_spec §O-2's never-silent contract (alerts.md:27 non-interrupting
    /// path).
    func testSuppressedCompactionFailureAnnouncesInsteadOfAlerting() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer)

        state.suppressCompactionFailureAlert()
        XCTAssertTrue(state.compactionAlertSuppressed)
        announcer.posts.removeAll()  // ignore any vault-open announcements

        state.handleVaultEvent(
            code: .compactionFailed, path: "a.md", message: "boom")
        XCTAssertNil(
            state.compactionFailure,
            "suppressed: no app-modal alert (alerts.md:27 — not actionable)")
        XCTAssertEqual(
            announcer.posts.map(\.message), ["boom"],
            "never silent (o_spec §O-2): the verbatim message rides the polite AX channel")
        XCTAssertEqual(
            announcer.posts.first?.priority, .medium,
            "polite (non-interrupting), not assertive")
    }

    /// The suppression opt-out persists: a fresh AppState over the same prefs
    /// store loads it (#881), so the choice survives relaunch.
    func testCompactionSuppressionPersistsAcrossAppStateInit() async throws {
        let announcer = RecordingAnnouncer()
        let store = PreferencesStore(
            defaults: UserDefaults(suiteName: UUID().uuidString)!)
        let first = AppState(
            recentsStore: nil,
            externalOpener: { _ in true },
            preferencesStore: store,
            announcer: announcer)
        XCTAssertFalse(first.compactionAlertSuppressed, "default: alert shows")
        first.suppressCompactionFailureAlert()

        let second = AppState(
            recentsStore: nil,
            externalOpener: { _ in true },
            preferencesStore: store,
            announcer: announcer)
        XCTAssertTrue(
            second.compactionAlertSuppressed,
            "the persisted opt-out loads on init")
    }

    // MARK: - Settings round-trip

    func testRetentionRoundTripsThroughPrefsJson() async throws {
        let announcer = RecordingAnnouncer()
        let (state, dir) = try await openVault(announcer: announcer)

        XCTAssertEqual(state.currentHistoryRetentionDays(), 90, "default")
        await state.applyHistoryRetention(days: 180)
        XCTAssertNil(state.historyAlert)
        XCTAssertEqual(state.currentHistoryRetentionDays(), 180, "live-applied")

        let prefs = try Data(
            contentsOf: dir.appendingPathComponent(".slate/prefs.json"))
        let root = try JSONSerialization.jsonObject(with: prefs) as? [String: Any]
        let history = root?["history"] as? [String: Any]
        XCTAssertEqual(history?["retention_days"] as? Int, 180, "persisted")
    }

    /// Adversarial round 1 High: the Rust history writer and the Swift
    /// bibliography writer race on ONE prefs.json. Both hold the
    /// `prefs.json.lock` flock across their read-modify-write, so
    /// neither section is ever lost to the other's rename. Without the
    /// lock this test fails within a few rounds.
    func testConcurrentPrefsWritersPreserveBothSections() async throws {
        let announcer = RecordingAnnouncer()
        let (state, dir) = try await openVault(announcer: announcer)
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        // The store the open would hand the Settings writer: anchored to the
        // vault's admitted identity (#1442), shared by every round below.
        let store = PrefsJsonStore(
            vaultRoot: dir, rootIdentity: AppState.vaultRootIdentity(of: dir))
        try store.writeBibliographyPrefs(
            BibliographyPrefs(
                sources: [], defaultStyle: "style.csl", additionalStyles: []))

        for round in 1...12 {
            let days = UInt32(30 + round)
            // Each writer hands its failure back instead of swallowing it, so
            // a refused or failed write fails this round rather than passing
            // on the sections an earlier write left behind.
            async let history: (any Error)? = Task.detached {
                do {
                    try session.setHistoryPrefs(
                        prefs: HistoryPrefs(retentionDays: days))
                    return nil
                } catch {
                    return error
                }
            }.value
            async let bibliography: (any Error)? = Task.detached {
                do {
                    try store.writeBibliographyPrefs(
                        BibliographyPrefs(
                            sources: [], defaultStyle: "style.csl",
                            additionalStyles: ["round\(round).csl"]))
                    return nil
                } catch {
                    return error
                }
            }.value
            let (historyError, bibliographyError) = await (history, bibliography)
            XCTAssertNil(
                historyError,
                "round \(round): the history write failed: \(String(describing: historyError))")
            XCTAssertNil(
                bibliographyError,
                "round \(round): the bibliography write failed: "
                    + String(describing: bibliographyError))

            let data = try Data(
                contentsOf: dir.appendingPathComponent(".slate/prefs.json"))
            let root =
                try JSONSerialization.jsonObject(with: data) as? [String: Any]
            XCTAssertNotNil(
                root?["history"], "round \(round): history section lost")
            let bibliographySection = root?["bibliography"] as? [String: Any]
            XCTAssertNotNil(
                bibliographySection, "round \(round): bibliography section lost")
            XCTAssertEqual(
                bibliographySection?["additional_styles"] as? [String],
                ["round\(round).csl"],
                "round \(round): this round's bibliography write did not land")
        }
    }

    // MARK: - Pure panel helpers

    func testCompareSelectionModelTransitions() {
        typealias P = HistoryPanel
        // 0 → 1 → 2 selections accumulate.
        var sel = P.compareSelection(afterToggling: 5, on: true, current: [])
        XCTAssertEqual(sel, [5])
        sel = P.compareSelection(afterToggling: 2, on: true, current: sel)
        XCTAssertEqual(sel, [5, 2])
        // Third selection replaces the OLDER (higher position = 5).
        sel = P.compareSelection(afterToggling: 0, on: true, current: sel)
        XCTAssertEqual(sel, [2, 0])
        // Deselect just removes.
        sel = P.compareSelection(afterToggling: 2, on: false, current: sel)
        XCTAssertEqual(sel, [0])
        // Duplicate-hash rows are independent: identity is position,
        // so toggling one position never touches another.
        sel = P.compareSelection(afterToggling: 7, on: true, current: [3])
        XCTAssertEqual(sel, [3, 7])
        // Re-selecting an already-selected position is a no-op.
        sel = P.compareSelection(afterToggling: 7, on: true, current: [3, 7])
        XCTAssertEqual(sel, [3, 7])
    }

    /// The diff icon mapping is total and lands in the right family —
    /// added/removed/edited tinting never falls through to a generic
    /// glyph for the content classes.
    func testDiffOpClassSymbolFamilies() {
        XCTAssertEqual(DiffOperationList.symbol(for: .headingAdded), .diffAdded)
        XCTAssertEqual(DiffOperationList.symbol(for: .paragraphAdded), .diffAdded)
        XCTAssertEqual(DiffOperationList.symbol(for: .listItemAdded), .diffAdded)
        XCTAssertEqual(DiffOperationList.symbol(for: .headingRemoved), .diffRemoved)
        XCTAssertEqual(DiffOperationList.symbol(for: .paragraphRemoved), .diffRemoved)
        XCTAssertEqual(DiffOperationList.symbol(for: .listItemRemoved), .diffRemoved)
        XCTAssertEqual(DiffOperationList.symbol(for: .headingEdited), .diffEdited)
        XCTAssertEqual(DiffOperationList.symbol(for: .paragraphEdited), .diffEdited)
        XCTAssertEqual(DiffOperationList.symbol(for: .listItemEdited), .diffEdited)
        XCTAssertEqual(DiffOperationList.symbol(for: .propertySet), .addProperty)
        XCTAssertEqual(DiffOperationList.symbol(for: .propertyRemoved), .addProperty)
        XCTAssertEqual(DiffOperationList.symbol(for: .taskStatusChanged), .tasksLeaf)
        XCTAssertEqual(DiffOperationList.symbol(for: .codeBlockEdited), .code)
        XCTAssertEqual(DiffOperationList.symbol(for: .mathBlockEdited), .math)
        XCTAssertEqual(DiffOperationList.symbol(for: .diagramEdited), .diagram)
        XCTAssertEqual(DiffOperationList.symbol(for: .tableEdited), .diffEdited)
        XCTAssertEqual(DiffOperationList.symbol(for: .other), .diffEdited)
    }

    // MARK: - PresentationReady (§D contrast + §E render, both appearances)

    /// The panel's text roles clear the project APCA floor, measured
    /// in both appearances — secondary text and annotation-chip text
    /// on their actual backgrounds. Lc values are printed (the DoD's
    /// "numbers in the PR" evidence).
    func testHistoryTextRolesClearContrastFloor() {
        let pairings: [(name: String, text: NSColor, surface: NSColor)] = [
            ("history secondary text on surface", .tokenTextSecondary, .tokenSurface),
            (
                "annotation chip text on chip fill", .tokenTextSecondary,
                .tokenSurfaceSecondary
            ),
        ]
        PresentationReady.assertContrastFloor(pairings)
        for pairing in pairings {
            for name in PresentationReady.appearanceNames {
                guard let appearance = NSAppearance(named: name) else { continue }
                let lc = APCAContrast.lc(
                    text: pairing.text, background: pairing.surface, for: appearance)
                print("APCA \(pairing.name) [\(name.rawValue)]: Lc \(lc)")
            }
        }
    }

    /// The panel renders to a finite, non-empty size in both
    /// appearances (per-appearance crash / failed-render smoke).
    func testHistoryPanelRendersInBothAppearances() {
        let state = makeAppState(announcer: RecordingAnnouncer())
        let view = HistoryPanel().environmentObject(state)
        PresentationReady.assertRendersInBothAppearances(view)
    }

    /// §7.3 inspection assert: the diff renderer is a single-column
    /// operation list — one plain AX element per operation — and no
    /// side-by-side textual diff exists anywhere in the panel source.
    func testDiffRenderingIsOperationListNeverSideBySide() throws {
        let source = try historyPanelSource()
        XCTAssertTrue(
            source.contains(".accessibilityElement(children: .ignore)"),
            "operation rows must be plain AX elements")
        XCTAssertTrue(
            source.contains("NEVER a side-by-side"),
            "the §7.3 contract comment must survive refactors")
        XCTAssertFalse(
            source.lowercased().contains("side-by-side diff view"),
            "no side-by-side rendering construct")
        // The renderer walks operations in order — a single ForEach
        // over `diff.operations`, not paired columns.
        XCTAssertTrue(source.contains("ForEach(Array(diff.operations.enumerated())"))
    }

    private func historyPanelSource() throws -> String {
        var cursor = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        for _ in 0..<8 {
            let candidate = cursor.appendingPathComponent(
                "Sources/SlateMac/HistoryPanel.swift")
            if FileManager.default.fileExists(atPath: candidate.path) {
                return try String(contentsOf: candidate, encoding: .utf8)
            }
            cursor = cursor.deletingLastPathComponent()
        }
        XCTFail("Could not locate HistoryPanel.swift from \(#filePath)")
        return ""
    }

    /// Two-version orientation: the OLDER selection (higher position)
    /// is `from`, the newer is `to`, regardless of toggle order.
    func testCompareEndpointsOrientation() {
        func version(_ position: UInt32, hash: String) -> VersionSummary {
            VersionSummary(
                positionFromTail: position, contentHashAfter: hash,
                timestampMs: 0, opKind: .editBatch, opCount: 1, byteDelta: 0,
                annotations: [], isMarker: false, audioFragment: "f")
        }
        let versions = [
            version(0, hash: "newest"), version(3, hash: "older"),
            version(7, hash: "oldest"),
        ]
        for positions in [[UInt32(3), 7], [UInt32(7), 3]] {
            let endpoints = HistoryPanel.compareEndpoints(
                positions: positions, in: versions)
            XCTAssertEqual(endpoints?.from.contentHashAfter, "oldest")
            XCTAssertEqual(endpoints?.to.contentHashAfter, "older")
        }
        XCTAssertNil(
            HistoryPanel.compareEndpoints(positions: [3], in: versions),
            "exactly two selections required")
        // Duplicate hashes resolve independently by position.
        let twins = [version(0, hash: "same"), version(5, hash: "same")]
        let endpoints = HistoryPanel.compareEndpoints(
            positions: [0, 5], in: twins)
        XCTAssertEqual(endpoints?.from.positionFromTail, 5)
        XCTAssertEqual(endpoints?.to.positionFromTail, 0)
    }

    /// The spec-pinned strings survive refactors (inspection asserts —
    /// the alert copy, the destructive role, and the BaselineCompacted
    /// caption all live in view code XCTest can't execute).
    func testPinnedCopyInspection() throws {
        let source = try historyPanelSource()
        XCTAssertTrue(source.contains(#""Restore version?""#))
        XCTAssertTrue(
            source.contains("This replaces the current content of"),
            "the pinned confirmation copy")
        XCTAssertTrue(
            source.contains("The replaced state remains available in version history."),
            "the pinned confirmation copy, second sentence")
        XCTAssertTrue(
            source.contains(#"Button("Restore", role: .destructive)"#),
            "destructive styling on the confirm action")
        XCTAssertTrue(
            source.contains(#""Earlier changes have been compacted.""#),
            "the BaselineCompacted caption")
        XCTAssertTrue(
            source.contains("case .noBaseline, .unchanged, nil:"),
            "Unchanged/NoBaseline render nothing — the four-state matrix")
        XCTAssertTrue(
            source.contains(
                #""Files deleted before Slate saved them go to the system Trash.""#),
            "the Deleted-segment footer")
        XCTAssertTrue(
            source.contains(#""No recently deleted files.""#)
                && source.contains(#""Select a note to see its history.""#),
            "the two empty states")
        // The HistoryUnavailable-specific restore copy lives in
        // AppState+History.swift (the Rust suite pins the error path
        // itself; this pins the exact user-facing sentence).
        let plumbing = try appStateHistorySource()
        XCTAssertTrue(
            plumbing.contains(
                "This version can't be restored: its history failed an integrity check."
            ), "the pinned integrity copy")
        XCTAssertTrue(
            plumbing.contains("Choose a different name."),
            "the pinned chosen-destination collision copy")
        // The occupied-ORIGINAL collision now raises the Restore As…
        // prompt (#795); its copy lives in the panel.
        XCTAssertTrue(
            source.contains("Restore the deleted file to a different location."),
            "the pinned Restore As… prompt copy")
    }

    /// Settings reseed (adversarial round 1 Medium): the History tab
    /// reseeds its retention picker when the vault changes while
    /// Settings stays mounted, and the programmatic reseed must not
    /// round-trip into set_history_prefs (view-local logic — pinned by
    /// inspection).
    func testSettingsReseedsAcrossVaultSwitchByInspection() throws {
        var cursor = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        var source = ""
        for _ in 0..<8 {
            let candidate = cursor.appendingPathComponent(
                "Sources/SlateMac/SettingsView.swift")
            if FileManager.default.fileExists(atPath: candidate.path) {
                source = (try? String(contentsOf: candidate, encoding: .utf8)) ?? ""
                break
            }
            cursor = cursor.deletingLastPathComponent()
        }
        XCTAssertTrue(
            source.contains(".onChange(of: appState.currentVaultURL)"),
            "the History tab reseeds on vault identity change")
        XCTAssertTrue(
            source.contains("await appState.applyHistoryRetention(days: newValue)"),
            "persistence rides the picker binding's setter...")
        XCTAssertFalse(
            source.contains("isReseeding"),
            "...with no suppression flag to desynchronize (round 2)")
    }

    private func appStateHistorySource() throws -> String {
        var cursor = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        for _ in 0..<8 {
            let candidate = cursor.appendingPathComponent(
                "Sources/SlateMac/AppState+History.swift")
            if FileManager.default.fileExists(atPath: candidate.path) {
                return try String(contentsOf: candidate, encoding: .utf8)
            }
            cursor = cursor.deletingLastPathComponent()
        }
        XCTFail("Could not locate AppState+History.swift from \(#filePath)")
        return ""
    }

    func testDateAndSizeFormattingHelpers() {
        let ms: Int64 = 1_783_650_000_000
        let date = HistoryPanel.formattedDate(ms: ms)
        XCTAssertFalse(date.isEmpty)
        // Absolute date first — the formatted string must not be a
        // bare relative phrase.
        XCTAssertFalse(date.lowercased().contains("ago"))
        let relative = HistoryPanel.relativeDate(
            ms: ms - 3_600_000,
            now: Date(timeIntervalSince1970: Double(ms) / 1000))
        XCTAssertTrue(relative.contains("hour"), "relative: \(relative)")
        XCTAssertEqual(HistoryPanel.formattedSize(bytes: 0), "Zero KB")
    }
}

// MARK: - Restore As… (#795)

extension HistoryPanelTests {
    func testOccupiedRecoveryRaisesRestoreAsPromptAndCompletes() async throws {
        let announcer = RecordingAnnouncer()
        let (state, vaultDir) = try await openVault(announcer: announcer)
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        let body = (0..<12).map { "keep line \($0)\n" }.joined()
        let r = try session.saveText(
            path: "lost.md", contents: body + "PHOENIX\n", expectedContentHash: nil)
        _ = try session.saveText(
            path: "lost.md", contents: body, expectedContentHash: r.newContentHash)
        try session.deleteFile(path: "lost.md")
        // Surface the remnant, THEN the squatter appears OUTSIDE the
        // index (external write, no rescan) — the reachable occupied-
        // destination case. An INDEXED squatter quarantines the
        // remnant at reconcile (never guess), so recovery wouldn't
        // list the file at all.
        _ = try session.scanInitial(cancel: CancelToken())
        try "squatter\n".write(
            to: vaultDir.appendingPathComponent("lost.md"),
            atomically: true, encoding: .utf8)

        await state.recoverDeleted(path: "lost.md")
        // The collision raises the destination prompt, not a dead-end
        // alert.
        XCTAssertNil(state.historyAlert)
        guard let prompt = state.historyRestoreAsPrompt else {
            return XCTFail("expected the Restore As… prompt")
        }
        XCTAssertEqual(prompt.source, .deletedFile(path: "lost.md"))
        XCTAssertEqual(prompt.suggestedPath, "lost (restored).md")

        state.historyRestoreAsPrompt = nil
        await state.performRestoreAs(prompt, destination: "lost-restored.md")
        XCTAssertEqual(try session.readText(path: "lost-restored.md"), body)
        XCTAssertEqual(
            try String(
                contentsOf: vaultDir.appendingPathComponent("lost.md"),
                encoding: .utf8),
            "squatter\n",
            "the squatter is untouched")
        XCTAssertTrue(
            announcer.posts.contains {
                $0.message == "Restored lost.md as lost-restored.md."
                    && $0.priority == .high
            }, "posts: \(announcer.posts)")
        XCTAssertEqual(
            state.selectedFilePath, "lost-restored.md",
            "selection (and focus) land on the new file")
        XCTAssertTrue(
            state.deletedFiles.allSatisfy { $0.path != "lost.md" },
            "the remnant left the Deleted list")
        // History followed the file to its new path.
        let page = try session.listVersions(
            path: "lost-restored.md", paging: Paging(cursor: nil, limit: 10))
        XCTAssertGreaterThanOrEqual(page.items.count, 3)
    }

    func testVersionRestoreAsMaterializesACopy() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer) {
            try self.write("v1 content\n", to: $0, name: "n.md")
        }
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        let r = try session.saveText(
            path: "n.md", contents: "v1 content\n", expectedContentHash: nil)
        _ = try session.saveText(
            path: "n.md", contents: "v2 content\n",
            expectedContentHash: r.newContentHash)

        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value

        state.requestRestoreAs(
            versionHash: r.newContentHash, formattedDate: "test date")
        guard let prompt = state.historyRestoreAsPrompt else {
            return XCTFail("expected the prompt")
        }
        XCTAssertEqual(
            prompt.source,
            .version(path: "n.md", hash: r.newContentHash, formattedDate: "test date"))
        state.historyRestoreAsPrompt = nil
        await state.performRestoreAs(prompt, destination: "n copy.md")

        XCTAssertEqual(try session.readText(path: "n copy.md"), "v1 content\n")
        XCTAssertEqual(
            try session.readText(path: "n.md"), "v2 content\n",
            "the original is untouched")
        XCTAssertTrue(
            announcer.posts.contains {
                $0.message == "Restored version from test date as n copy.md."
            }, "posts: \(announcer.posts)")
    }

    func testRestoreAsCollisionReRaisesThePrompt() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer)
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        _ = try session.saveText(
            path: "gone.md", contents: "recover me\n", expectedContentHash: nil)
        try session.deleteFile(path: "gone.md")
        _ = try session.saveText(
            path: "taken.md", contents: "occupied\n", expectedContentHash: nil)
        _ = try session.scanInitial(cancel: CancelToken())

        let prompt = RestoreAsPrompt(
            source: .deletedFile(path: "gone.md"),
            suggestedPath: "gone (restored).md",
            sessionID: ObjectIdentifier(session))
        await state.performRestoreAs(prompt, destination: "taken.md")
        XCTAssertEqual(
            state.historyAlert?.message,
            "A file already exists at taken.md. Choose a different name.")
        XCTAssertNotNil(
            state.historyRestoreAsPrompt, "the prompt re-raises for another try")
        XCTAssertEqual(
            try session.readText(path: "taken.md"), "occupied\n", "nothing written")
    }

    /// #1140 (#1123 follow-up; contract 30 TR-5): a version's Restore As…
    /// whose write LANDS and then fails to index is a restore. It speaks
    /// the restored sentence, then core's `CreatePublishedUnindexed` caveat,
    /// opens the copy, and neither re-raises the prompt nor shows "Can't
    /// restore" while the copy sits on disk (the pre-#1140 behaviour).
    /// Driven by core's `SLATE_TEST_FAULT_AFTER_WRITE` seam
    /// (`AfterWriteFault`).
    func testAnUnindexedRestoreAsFinishesAsACreate() async throws {
        let announcer = RecordingAnnouncer()
        let (state, dir) = try await openVault(announcer: announcer) {
            try self.write("v1 content\n", to: $0, name: "n.md")
        }
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        let r = try session.saveText(
            path: "n.md", contents: "v1 content\n", expectedContentHash: nil)
        _ = try session.saveText(
            path: "n.md", contents: "v2 content\n",
            expectedContentHash: r.newContentHash)
        state.selectedFilePath = "n.md"
        await state.noteLoadTask?.value
        await state.historyLoadTask?.value
        state.requestRestoreAs(
            versionHash: r.newContentHash, formattedDate: "test date")
        let prompt = try XCTUnwrap(state.historyRestoreAsPrompt)
        let destination = "Restored-\(UUID().uuidString).md"
        announcer.posts.removeAll()

        await AfterWriteFault.during(destination) {
            await state.commitRestoreAs(prompt, destination: destination)?.value
        }
        await state.noteLoadTask?.value

        // The copy exists: the version's bytes, on disk and through core.
        XCTAssertEqual(
            try String(contentsOf: dir.appendingPathComponent(destination), encoding: .utf8),
            "v1 content\n")
        XCTAssertEqual(try session.readText(path: destination), "v1 content\n")
        // The restored sentence, then the caveat: in that order, nothing else.
        XCTAssertEqual(
            announcer.posts.map(\.message),
            [
                "Restored version from test date as \(destination).",
                AfterWriteFault.caveat(for: destination),
            ])
        XCTAssertEqual(announcer.posts.map(\.priority), [.high, .medium])
        // The copy is open.
        XCTAssertEqual(state.selectedFilePath, destination)
        XCTAssertEqual(state.loadedFilePath, destination)
        // No second create, and never presented as a failure.
        XCTAssertEqual(
            try FileManager.default.contentsOfDirectory(atPath: dir.path)
                .filter { !$0.hasPrefix(".") }.sorted(),
            [destination, "n.md"].sorted())
        XCTAssertNil(state.historyRestoreAsPrompt, "the prompt is not re-raised")
        XCTAssertNil(state.historyAlert, "a landed restore is not \"Can't restore\"")
    }

    /// #2238, the twin of Windows'
    /// `ARecoverThatLandedUnindexedSaysRestoredThenTheCaveatAndRaisesNoAlert`:
    /// a deleted note's recovery whose bytes land and whose index commit
    /// then fails is a recovery. It speaks the restored sentence, then
    /// core's `CreatePublishedUnindexed` caveat, shows neither "Can't
    /// restore" nor the Restore As… prompt, and the note leaves the Deleted
    /// list. Driven by core's `SLATE_TEST_FAULT_AFTER_WRITE` seam
    /// (`AfterWriteFault`).
    func testARecoverThatLandedUnindexedSaysRestoredThenTheCaveatAndRaisesNoAlert() async throws {
        let announcer = RecordingAnnouncer()
        let (state, dir) = try await openVault(announcer: announcer)
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        let path = "Recovered-\(UUID().uuidString).md"
        _ = try session.saveText(
            path: path, contents: "recover me\n", expectedContentHash: nil)
        try session.deleteFile(path: path)
        // Remnants surface at the scan reconcile.
        _ = try session.scanInitial(cancel: CancelToken())
        await state.loadDeletedFiles()
        XCTAssertEqual(state.deletedFiles.map(\.path), [path])
        announcer.posts.removeAll()

        await AfterWriteFault.during(path) {
            await state.recoverDeleted(path: path)
        }

        // The note is back: its bytes, on disk and through core.
        XCTAssertEqual(
            try String(contentsOf: dir.appendingPathComponent(path), encoding: .utf8),
            "recover me\n")
        XCTAssertEqual(try session.readText(path: path), "recover me\n")
        // The restored sentence, then the caveat: in that order, nothing else.
        XCTAssertEqual(
            announcer.posts.map(\.message),
            ["Restored \(path).", AfterWriteFault.caveat(for: path)])
        XCTAssertEqual(announcer.posts.map(\.priority), [.high, .medium])
        XCTAssertNil(state.historyAlert, "a landed recovery is not \"Can't restore\"")
        XCTAssertNil(
            state.historyRestoreAsPrompt, "a landed recovery raises no Restore As… prompt")
        XCTAssertTrue(
            state.deletedFiles.allSatisfy { $0.path != path },
            "the recovered note left the Deleted list")
    }

    /// #2238, the twin of Windows'
    /// `ARecoverAsThatLandedUnindexedSaysRestoredAsThenTheCaveatAndRaisesNoAlert`:
    /// a deleted note's Restore As… whose copy lands and whose index commit
    /// then fails is a restore. It speaks the restored-as sentence, then
    /// core's caveat, opens the copy, shows no "Can't restore", does not
    /// re-raise the prompt, and the deleted note leaves the Deleted list.
    func testARecoverAsThatLandedUnindexedSaysRestoredAsThenTheCaveatAndRaisesNoAlert() async throws {
        let announcer = RecordingAnnouncer()
        let (state, dir) = try await openVault(announcer: announcer)
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        _ = try session.saveText(
            path: "gone.md", contents: "recover me\n", expectedContentHash: nil)
        try session.deleteFile(path: "gone.md")
        _ = try session.scanInitial(cancel: CancelToken())
        await state.loadDeletedFiles()
        XCTAssertEqual(state.deletedFiles.map(\.path), ["gone.md"])
        let prompt = RestoreAsPrompt(
            source: .deletedFile(path: "gone.md"),
            suggestedPath: "gone (restored).md",
            sessionID: ObjectIdentifier(session))
        let destination = "Recovered-\(UUID().uuidString).md"
        announcer.posts.removeAll()

        await AfterWriteFault.during(destination) {
            await state.performRestoreAs(prompt, destination: destination)
        }
        await state.noteLoadTask?.value

        // The copy exists: the deleted note's bytes, on disk and through core.
        XCTAssertEqual(
            try String(contentsOf: dir.appendingPathComponent(destination), encoding: .utf8),
            "recover me\n")
        XCTAssertEqual(try session.readText(path: destination), "recover me\n")
        // The restored sentence, then the caveat: in that order, nothing else.
        XCTAssertEqual(
            announcer.posts.map(\.message),
            [
                "Restored gone.md as \(destination).",
                AfterWriteFault.caveat(for: destination),
            ])
        XCTAssertEqual(announcer.posts.map(\.priority), [.high, .medium])
        // The copy is open.
        XCTAssertEqual(state.selectedFilePath, destination)
        XCTAssertEqual(state.loadedFilePath, destination)
        XCTAssertNil(state.historyRestoreAsPrompt, "the prompt is not re-raised")
        XCTAssertNil(state.historyAlert, "a landed recovery is not \"Can't restore\"")
        XCTAssertTrue(
            state.deletedFiles.allSatisfy { $0.path != "gone.md" },
            "the deleted note left the Deleted list")
    }

    /// Adversarial review: a prompt staged in vault A and confirmed
    /// after switching to vault B must do NOTHING — a matching deleted
    /// path in B would otherwise recover B's unrelated remnant to the
    /// chosen destination.
    func testRestoreAsAcrossVaultSwitchIsDropped() async throws {
        let announcer = RecordingAnnouncer()
        let (state, _) = try await openVault(announcer: announcer)
        guard let sessionA = state.currentSession else {
            return XCTFail("no session")
        }
        _ = try sessionA.saveText(
            path: "gone.md", contents: "vault A remnant\n", expectedContentHash: nil)
        try sessionA.deleteFile(path: "gone.md")
        _ = try sessionA.scanInitial(cancel: CancelToken())

        let prompt = RestoreAsPrompt(
            source: .deletedFile(path: "gone.md"),
            suggestedPath: "gone (restored).md",
            sessionID: ObjectIdentifier(sessionA))

        // Vault B ALSO has a deleted "gone.md" — the collision target.
        let dirB = FileManager.default.temporaryDirectory
            .appendingPathComponent("restore-as-b-\(UUID().uuidString)")
        try FileManager.default.createDirectory(
            at: dirB, withIntermediateDirectories: true)
        addTempDirForRestoreAs(dirB)
        state.openVault(at: dirB)
        await state.scanTask?.value
        guard let sessionB = state.currentSession else {
            return XCTFail("no session B")
        }
        _ = try sessionB.saveText(
            path: "gone.md", contents: "vault B remnant\n", expectedContentHash: nil)
        try sessionB.deleteFile(path: "gone.md")
        _ = try sessionB.scanInitial(cancel: CancelToken())

        await state.performRestoreAs(prompt, destination: "gone (restored).md")
        XCTAssertThrowsError(
            try sessionB.readText(path: "gone (restored).md"),
            "vault B must not gain a restored file from vault A's prompt")
        XCTAssertNil(state.historyAlert)
    }

    private func addTempDirForRestoreAs(_ dir: URL) {
        tempDirs.append(dir)
    }

    func testRestoredCopyPathSuggestions() {
        XCTAssertEqual(
            AppState.restoredCopyPath(for: "notes/n.md"), "notes/n (restored).md")
        XCTAssertEqual(
            AppState.restoredCopyPath(
                for: "n.md", existing: ["n (restored).md", "n (restored 2).md"]),
            "n (restored 3).md")
        XCTAssertEqual(
            AppState.restoredCopyPath(for: "diagram.canvas"),
            "diagram (restored).canvas")
    }

    // MARK: - Day grouping (#798)

    private static func utcCalendar() -> Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = TimeZone(identifier: "UTC")!
        calendar.locale = Locale(identifier: "en_US_POSIX")
        return calendar
    }

    private static func utcDate(
        _ year: Int, _ month: Int, _ day: Int, hour: Int = 12
    ) -> Date {
        utcCalendar().date(
            from: DateComponents(year: year, month: month, day: day, hour: hour))!
    }

    private static func summary(
        _ position: UInt32, at date: Date, marker: Bool = false
    ) -> VersionSummary {
        VersionSummary(
            positionFromTail: position, contentHashAfter: "h\(position)",
            timestampMs: Int64(date.timeIntervalSince1970 * 1000), opKind: .editBatch,
            opCount: 1, byteDelta: 0, annotations: [], isMarker: marker,
            audioFragment: "f\(position)")
    }

    /// Consecutive-run grouping: newest-first input, one group per day
    /// run, order preserved, and a backwards-clock interleave yields
    /// TWO same-titled groups with distinct ids — never a reorder.
    func testDayGroupsGroupConsecutiveRunsNewestFirst() {
        let calendar = Self.utcCalendar()
        let now = Self.utcDate(2026, 7, 11)
        let versions = [
            Self.summary(0, at: Self.utcDate(2026, 7, 11, hour: 10)),
            Self.summary(1, at: Self.utcDate(2026, 7, 11, hour: 9)),
            Self.summary(2, at: Self.utcDate(2026, 7, 9)),
            // Backwards clock: a July 11 timestamp BELOW a July 9 one.
            Self.summary(3, at: Self.utcDate(2026, 7, 11, hour: 8)),
            Self.summary(4, at: Self.utcDate(2026, 7, 8)),
        ]
        let groups = HistoryPanel.dayGroups(versions, calendar: calendar, now: now)
        XCTAssertEqual(groups.count, 4)
        XCTAssertEqual(groups.map(\.title), [
            "Today", "Thursday, July 9, 2026", "Today", "Wednesday, July 8, 2026",
        ])
        XCTAssertEqual(
            groups.map { $0.versions.map(\.positionFromTail) },
            [[0, 1], [2], [3], [4]],
            "list order preserved exactly")
        XCTAssertEqual(Set(groups.map(\.id)).count, 4, "run ids stay distinct")
    }

    func testDayTitlesTodayYesterdayAndFormatted() {
        let calendar = Self.utcCalendar()
        let now = Self.utcDate(2026, 7, 11)
        XCTAssertEqual(
            HistoryPanel.dayTitle(
                day: calendar.startOfDay(for: now), calendar: calendar, now: now),
            "Today")
        XCTAssertEqual(
            HistoryPanel.dayTitle(
                day: calendar.startOfDay(for: Self.utcDate(2026, 7, 10)),
                calendar: calendar, now: now),
            "Yesterday")
        XCTAssertEqual(
            HistoryPanel.dayTitle(
                day: calendar.startOfDay(for: Self.utcDate(2026, 7, 4)),
                calendar: calendar, now: now),
            "Saturday, July 4, 2026")
    }

    /// The header utterance carries title, count (singular pinned),
    /// and collapse state — the AX contract for the headings rotor.
    func testGroupHeaderLabelContract() {
        XCTAssertEqual(
            HistoryPanel.groupHeaderLabel(title: "Today", count: 3, collapsed: false),
            "Today, 3 versions, expanded")
        XCTAssertEqual(
            HistoryPanel.groupHeaderLabel(title: "Yesterday", count: 1, collapsed: true),
            "Yesterday, 1 version, collapsed")
    }

    /// Grouping composes with the marker filter: hidden markers never
    /// produce an empty day section.
    func testDayGroupingComposesWithMarkerFilter() {
        let calendar = Self.utcCalendar()
        let now = Self.utcDate(2026, 7, 11)
        let versions = [
            Self.summary(0, at: Self.utcDate(2026, 7, 11)),
            Self.summary(1, at: Self.utcDate(2026, 7, 10), marker: true),
            Self.summary(2, at: Self.utcDate(2026, 7, 9)),
        ]
        let visible = HistoryPanel.visible(versions, showMarkers: false)
        let groups = HistoryPanel.dayGroups(visible, calendar: calendar, now: now)
        XCTAssertEqual(groups.map(\.title), ["Today", "Thursday, July 9, 2026"])
        XCTAssertFalse(
            groups.contains { $0.versions.isEmpty },
            "no empty sections from filtered markers")
    }

    /// Pagination appends older versions; a run's id keys on its first
    /// (newest) position, so existing groups — and any collapse state
    /// keyed on them — survive "Show older versions".
    func testDayGroupIdsStableAcrossPagination() {
        let calendar = Self.utcCalendar()
        let now = Self.utcDate(2026, 7, 11)
        let firstPage = [
            Self.summary(0, at: Self.utcDate(2026, 7, 11, hour: 10)),
            Self.summary(1, at: Self.utcDate(2026, 7, 10, hour: 9)),
        ]
        let secondPage = firstPage + [
            Self.summary(2, at: Self.utcDate(2026, 7, 10, hour: 8)),
            Self.summary(3, at: Self.utcDate(2026, 7, 6)),
        ]
        let before = HistoryPanel.dayGroups(firstPage, calendar: calendar, now: now)
        let after = HistoryPanel.dayGroups(secondPage, calendar: calendar, now: now)
        XCTAssertEqual(before.map(\.id), Array(after.map(\.id).prefix(2)))
        XCTAssertEqual(
            after[1].versions.map(\.positionFromTail), [1, 2],
            "the Yesterday run extended in place")
        XCTAssertEqual(after.count, 3)
    }

    /// Cross-note/vault leak regression (codex rounds 1+2 on #798):
    /// collapse keys are day+position, which different notes reuse
    /// independently — so the selection observer must (a) reset all
    /// three per-note view states and (b) live on the ALWAYS-MOUNTED
    /// root, not inside the selected-note subtree, which unmounts on
    /// selection → nil (vault close/switch) and would miss exactly the
    /// transition that carries stale state into the next vault.
    /// Inspection asserts, the established §7.3 style.
    func testSelectionObserverResetsViewStateFromTheRoot() throws {
        let source = try historyPanelSource()
        let handlerRange = try XCTUnwrap(
            source.range(
                of: #"\.onChange\(of: appState\.selectedFilePath\) \{[^}]*\}"#,
                options: .regularExpression),
            "the selection observer exists")
        let handler = source[handlerRange]
        for reset in ["collapsedDayGroups = []", "comparePositions = []", "inlineDiff = nil"] {
            XCTAssertTrue(handler.contains(reset), "resets \(reset): \(handler)")
        }
        // Exactly one such observer…
        XCTAssertNil(
            source[handlerRange.upperBound...].range(
                of: #"\.onChange\(of: appState\.selectedFilePath\)"#,
                options: .regularExpression),
            "a single selection observer")
        // …and it lives in `body`'s root modifier chain (after the
        // restore-as prompt observer, which is on the root), NOT in
        // thisNoteSegment's conditional subtree.
        let rootAnchor = try XCTUnwrap(
            source.range(of: ".onChange(of: appState.historyRestoreAsPrompt)"))
        let subtreeAnchor = try XCTUnwrap(
            source.range(of: "private var thisNoteSegment: some View"))
        XCTAssertTrue(
            handlerRange.lowerBound > rootAnchor.lowerBound
                && handlerRange.lowerBound < subtreeAnchor.lowerBound,
            "observer sits on the always-mounted root")
    }

    // MARK: - VaultEventListener broadening (#802)

    /// uniffi conformance, foreign direction: a Swift adapter
    /// registered through the FFI hears the core's file-change and
    /// index-phase events for real session mutations. (The Rust
    /// direction — every write path's emission — is pinned in
    /// slate-core's events.rs battery.)
    func testBroadenedVaultEventsCrossTheFfi() async throws {
        let (state, _) = try await openVault(announcer: RecordingAnnouncer())
        guard let session = state.currentSession else {
            return XCTFail("no session")
        }
        let changes = Locked<[FileChangeEvent]>([])
        let phases = Locked<[(IndexPhase, UInt64)]>([])
        let adapter = VaultEventAdapter(
            appState: state,
            onFileChangeHook: { event in changes.mutate { $0.append(event) } },
            onIndexPhaseHook: { phase, seen in phases.mutate { $0.append((phase, seen)) } })
        let token = session.registerEventListener(listener: adapter)
        defer { session.unregisterEventListener(token: token) }

        _ = try session.saveText(path: "e.md", contents: "one\n", expectedContentHash: nil)
        let report = try session.saveText(
            path: "e.md", contents: "two\n",
            expectedContentHash: nil)
        _ = report
        _ = try session.renameFile(path: "e.md", newName: "f.md")
        try session.deleteFile(path: "f.md")
        _ = try session.scanInitial(cancel: CancelToken())

        let kinds = changes.value.map(\.kind)
        XCTAssertEqual(
            kinds, [.created, .modified, .renamed, .deleted],
            "the four kinds arrive in mutation order")
        XCTAssertEqual(changes.value[2].path, "f.md")
        XCTAssertEqual(changes.value[2].previousPath, "e.md")
        let phaseKinds = phases.value.map(\.0)
        XCTAssertEqual(
            phaseKinds,
            [.scanStarted, .reconcileStarted, .reconcileFinished, .scanFinished])
        XCTAssertEqual(
            phases.value.last?.1, 0,
            "the vault is empty again by scan time — count rides ScanFinished")
    }
}

/// Minimal lock box for test observation from nonisolated callbacks.
final class Locked<T>: @unchecked Sendable {
    private let lock = NSLock()
    private var inner: T
    init(_ value: T) { inner = value }
    var value: T {
        lock.lock()
        defer { lock.unlock() }
        return inner
    }
    func mutate(_ body: (inout T) -> Void) {
        lock.lock()
        defer { lock.unlock() }
        body(&inner)
    }
}
