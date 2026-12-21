// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

import XCTest

@testable import SlateMac

/// Plan 47 CB-45c (#1718, CB-45's design, phase 2): the Files tree's
/// directory pages, the file inventory and summary, and the tag reads go
/// through the session's read-only second connection, so they answer while
/// a scan holds the session's connection, from the index as it stood before
/// the scan. One fact for each read with a Mac consumer: the tree's levels
/// (`FileTreeSidebar.swift`, `listDirChildrenPage`), the sidebar filter's
/// level drain (`listDirFilesPage`), the inventory and the Bases note choice
/// (`listFiles`), row metadata and the folder-note check (`getFileSummary`),
/// the Tags section and the tag editor's Add (`tagTree`), Bases' tag choices
/// (`listTags`) and the tag editor's Remove (`tagsForFiles`). Core's facts
/// are in `crates/slate-core/src/session/tests/tree_read_connection.rs`.
///
/// Plan 47 CB-45d (#1718, phase 3) adds the three reads it moved: search
/// (`AppState.swift`, `fullTextSearch`), the sidebar filter and the
/// dual-pane list (`filterFiles`) and the Untagged list (`untaggedFiles`).
/// Core's facts are in
/// `crates/slate-core/src/session/tests/search_read_connection.rs`.
final class FileTreeReadConnectionTests: XCTestCase {
    private var tempDir: URL!

    override func setUpWithError() throws {
        try super.setUpWithError()
        tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("slate-tree-read-connection-\(UUID().uuidString)")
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

    /// What a read on another thread answered.
    private final class Answer<Value>: @unchecked Sendable {
        private let lock = NSLock()
        private var stored: Result<Value, Error>?

        var value: Result<Value, Error>? {
            lock.lock()
            defer { lock.unlock() }
            return stored
        }

        func set(_ answer: Result<Value, Error>) {
            lock.lock()
            stored = answer
            lock.unlock()
        }
    }

    /// Twenty notes in `f/` tagged `#keep`, scanned; then, outside Slate,
    /// `f/note0.md` retagged `#fresh` and five `#fresh` notes added to `f/`.
    private func changedVault() throws -> VaultSession {
        let vault = tempDir.appendingPathComponent("vault")
        let folder = vault.appendingPathComponent("f")
        try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        for index in 0..<20 {
            try Data("# Note \(index)\n\nBody #keep\n".utf8)
                .write(to: folder.appendingPathComponent("note\(index).md"))
        }
        let session = try VaultSession.openFilesystem(rootPath: vault.path)
        _ = try session.scanInitial(cancel: CancelToken())
        try Data("# Note 0\n\nBody #fresh\n".utf8)
            .write(to: folder.appendingPathComponent("note0.md"))
        for index in 0..<5 {
            try Data("# Outside \(index)\n\nBody #fresh\n".utf8)
                .write(to: folder.appendingPathComponent("outside\(index).md"))
        }
        return session
    }

    /// `changedVault()` and, also outside Slate, one note with no tag.
    private func untaggedVault() throws -> VaultSession {
        let session = try changedVault()
        try Data("# Plain\n\nNo tag here.\n".utf8)
            .write(
                to: tempDir.appendingPathComponent("vault").appendingPathComponent("f")
                    .appendingPathComponent("plain.md"))
        return session
    }

    /// Holds a rescan of `vault` (`changedVault()` when none is given) at its
    /// first file, issues `read` through the session on another thread, and
    /// asserts it answered within 15 s while the scan was held (the listener
    /// holds it up to 60 s, so a read that waits for the scan never answers
    /// in the window; the window is wide so a loaded runner does not fail a
    /// read that did not wait). Returns the answer, whenever it came, once
    /// the scan has finished.
    private func answerWhileAScanHoldsTheWriter<Value>(
        in vault: VaultSession? = nil,
        _ read: @escaping (VaultSession) throws -> Value,
        file: StaticString = #filePath,
        line: UInt = #line
    ) throws -> Value {
        let session = try vault ?? changedVault()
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
            hold.held.wait(timeout: .now() + 30), .success, "the rescan reached its first file",
            file: file, line: line)

        let answer = Answer<Value>()
        let answered = DispatchSemaphore(value: 0)
        DispatchQueue.global().async {
            answer.set(Result { try read(session) })
            answered.signal()
        }

        let answeredWhileHeld = answered.wait(timeout: .now() + 15) == .success
        XCTAssertTrue(
            answeredWhileHeld,
            "the read did not answer within 15 s while the scan held the session's connection",
            file: file, line: line)
        hold.release.signal()
        if !answeredWhileHeld {
            _ = answered.wait(timeout: .now() + 30)
        }
        return try XCTUnwrap(answer.value, file: file, line: line).get()
    }

    func testListDirChildrenPageAnswersWhileAScanHoldsTheWriter() throws {
        let page = try answerWhileAScanHoldsTheWriter {
            try $0.listDirChildrenPage(
                parentPath: "f", paging: Paging(cursor: nil, limit: 100), cancel: CancelToken())
        }
        XCTAssertEqual(page.files.count, 20, "the folder as it stood before the scan")
    }

    func testListDirFilesPageAnswersWhileAScanHoldsTheWriter() throws {
        let page = try answerWhileAScanHoldsTheWriter {
            try $0.listDirFilesPage(
                parentPath: "f", paging: Paging(cursor: nil, limit: 100), cancel: CancelToken())
        }
        XCTAssertEqual(page.files.count, 20, "the folder as it stood before the scan")
    }

    func testListFilesAnswersWhileAScanHoldsTheWriter() throws {
        let page = try answerWhileAScanHoldsTheWriter {
            try $0.listFiles(
                filter: .all, paging: Paging(cursor: nil, limit: 100), cancel: CancelToken())
        }
        XCTAssertEqual(page.totalFiltered, 20, "the inventory as it stood before the scan")
    }

    func testGetFileSummaryAnswersWhileAScanHoldsTheWriter() throws {
        let summary = try answerWhileAScanHoldsTheWriter {
            try $0.getFileSummary(path: "f/outside0.md")
        }
        XCTAssertNil(summary, "a note the scan adds is not in the index before the scan")
    }

    func testTagTreeAnswersWhileAScanHoldsTheWriter() throws {
        let tree = try answerWhileAScanHoldsTheWriter { try $0.tagTree() }
        XCTAssertEqual(
            tree.entries.map(\.full), ["keep"], "the tags as they stood before the scan")
        XCTAssertEqual(tree.entries.first?.fileCount, 20)
    }

    func testListTagsAnswersWhileAScanHoldsTheWriter() throws {
        let tags = try answerWhileAScanHoldsTheWriter { try $0.listTags() }
        XCTAssertEqual(tags, ["keep"], "the tags as they stood before the scan")
    }

    func testTagsForFilesAnswersWhileAScanHoldsTheWriter() throws {
        let counts = try answerWhileAScanHoldsTheWriter {
            try $0.tagsForFiles(paths: ["f/note0.md"])
        }
        XCTAssertEqual(
            counts.map(\.tag), ["keep"], "the note's tags as they stood before the scan")
    }

    func testFullTextSearchAnswersWhileAScanHoldsTheWriter() throws {
        let session = try changedVault()
        let search: (VaultSession) throws -> QueryResultSet = {
            try $0.fullTextSearch(query: "fresh", scope: .vault, cancel: CancelToken())
        }
        let held = try answerWhileAScanHoldsTheWriter(in: session, search)
        XCTAssertEqual(held.rows.count, 0, "no note held the word before the scan")
        XCTAssertEqual(try search(session).rows.count, 6, "the scan's notes once it finished")
    }

    func testFilterFilesAnswersWhileAScanHoldsTheWriter() throws {
        let session = try changedVault()
        let filter: (VaultSession) throws -> SidebarFilterPage = {
            try $0.filterFiles(
                query: "", scopeDir: "f", scopeTag: nil, dateWindows: [],
                paging: Paging(cursor: nil, limit: 100))
        }
        let held = try answerWhileAScanHoldsTheWriter(in: session, filter)
        XCTAssertEqual(held.total, 20, "the folder as it stood before the scan")
        XCTAssertEqual(try filter(session).total, 25, "the scan's notes once it finished")
    }

    func testUntaggedFilesAnswersWhileAScanHoldsTheWriter() throws {
        let session = try untaggedVault()
        let untagged: (VaultSession) throws -> SidebarFilterPage = {
            try $0.untaggedFiles(paging: Paging(cursor: nil, limit: 100))
        }
        let held = try answerWhileAScanHoldsTheWriter(in: session, untagged)
        XCTAssertEqual(held.total, 0, "every note had a tag before the scan")
        XCTAssertEqual(try untagged(session).total, 1, "the scan's untagged note once it finished")
    }
}
