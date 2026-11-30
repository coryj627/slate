// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

import XCTest

@testable import SlateMac

/// Plan 47 CB-45b (#1718, CB-45's design): Quick Open's indexed rank reads
/// through the session's read-only second connection, so it answers while a
/// scan holds the session's connection. The Mac's Quick Open ranks a host
/// list today and never calls the indexed rank, so this fact is the one run
/// of the read connection on macOS, through the anchored `unix-posix` open,
/// until CB-45c moves the tree's reads (#1954). The Windows twin has the
/// same name.
final class QuickOpenReadConnectionTests: XCTestCase {
    private var tempDir: URL!

    override func setUpWithError() throws {
        try super.setUpWithError()
        tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("slate-read-connection-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: tempDir)
        try super.tearDownWithError()
    }

    /// Holds a scan inside its first `fileIndexed` callback. Core calls it on
    /// the scan's thread with the session's connection held and the scan's
    /// transaction open; the listener's contract says not to block, and this
    /// one blocks on purpose.
    private final class HoldingListener: ScanProgressListener, @unchecked Sendable {
        let held = DispatchSemaphore(value: 0)
        let release = DispatchSemaphore(value: 0)
        private let lock = NSLock()
        private var seenFirst = false

        func onProgress(event: ScanProgress) {
            guard case .fileIndexed = event else { return }
            lock.lock()
            let isFirst = !seenFirst
            seenFirst = true
            lock.unlock()
            guard isFirst else { return }
            held.signal()
            _ = release.wait(timeout: .now() + 60)
        }
    }

    /// What a rank on another thread answered.
    private final class Answer: @unchecked Sendable {
        private let lock = NSLock()
        private var stored: Result<UInt64, Error>?

        var value: Result<UInt64, Error>? {
            lock.lock()
            defer { lock.unlock() }
            return stored
        }

        func set(_ answer: Result<UInt64, Error>) {
            lock.lock()
            stored = answer
            lock.unlock()
        }
    }

    /// A rescan held at its first file; Quick Open's indexed rank through the
    /// session answers within 2 s while it is held, from the index as it
    /// stood before the scan.
    func testAQuickOpenRankAnswersWhileAScanHoldsTheWriter() throws {
        let vault = tempDir.appendingPathComponent("vault")
        try FileManager.default.createDirectory(at: vault, withIntermediateDirectories: true)
        for index in 0..<20 {
            try Data("# Note \(index)\n".utf8)
                .write(to: vault.appendingPathComponent("note\(index).md"))
        }
        let session = try VaultSession.openFilesystem(rootPath: vault.path)
        _ = try session.scanInitial(cancel: CancelToken())
        for index in 0..<5 {
            // Matched by the query, so the scan's result counts 25.
            try Data("# Outside\n".utf8)
                .write(to: vault.appendingPathComponent("note-outside\(index).md"))
        }

        let hold = HoldingListener()
        let scanned = DispatchSemaphore(value: 0)
        DispatchQueue.global().async {
            _ = try? session.rescanWithProgress(cancel: CancelToken(), listener: hold)
            scanned.signal()
        }
        defer {
            hold.release.signal()
            _ = scanned.wait(timeout: .now() + 60)
        }
        XCTAssertEqual(
            hold.held.wait(timeout: .now() + 30), .success, "the rescan reached its first file")

        let answer = Answer()
        let ranked = DispatchSemaphore(value: 0)
        DispatchQueue.global().async {
            answer.set(
                Result {
                    try session.switcherRankTopIndexed(
                        query: "note", recentPaths: [], limit: 50, cancel: CancelToken()
                    ).total
                })
            ranked.signal()
        }

        let answeredWhileHeld = ranked.wait(timeout: .now() + 2) == .success
        XCTAssertTrue(
            answeredWhileHeld,
            "the rank did not answer within 2 s while the scan held the session's connection")
        hold.release.signal()
        if !answeredWhileHeld {
            _ = ranked.wait(timeout: .now() + 30)
        }
        XCTAssertEqual(try answer.value?.get(), 20, "the index as it stood before the scan")
    }
}
