// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

import AppKit
import XCTest

@testable import SlateMac

/// #2255: an export or a copy of a view the engine could not run is refused
/// in the engine's words and writes nothing, as on Windows
/// (`BasesExportTests.cs`, the same test names). Before #2255 core composed
/// the view's header row alone, and the Mac exported or copied it as a
/// success. The export's own sentence follows its save panel, which a test
/// cannot answer, so the export facts read what the panel's caller is handed:
/// `basesExportToSavePanel` composes through `basesExportText` before it
/// shows the panel, and says `basesViewExportFailed` with the refusal's
/// `localizedDescription` instead of showing it.
@MainActor
final class BasesExportTests: XCTestCase {
    /// The engine's words for `Queries/Search.base`: the full-text index
    /// refuses a bare AND, so the view says the function, then core's
    /// sentence (`FILE_MATCHES_REFUSED` in core's `tests/bases_engine.rs`).
    /// Pushed down, it names no row.
    private static let refused =
        "file.matches: Check the quotes, symbols and operators in your search."

    private var tempDir: URL!

    override func setUpWithError() throws {
        try super.setUpWithError()
        tempDir = FileManager.default.temporaryDirectory
            .appendingPathComponent("slate-bases-export-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: tempDir, withIntermediateDirectories: true)
    }

    override func tearDownWithError() throws {
        try? FileManager.default.removeItem(at: tempDir)
        try super.tearDownWithError()
    }

    /// One note, `Queries/Search.base`, whose filter the engine cannot run,
    /// and `Queries/Nowhere.base`, whose filter matches no note; scanned.
    private func makeAppState() async throws -> AppState {
        let vault = tempDir.appendingPathComponent("vault-\(UUID().uuidString)")
        try FileManager.default.createDirectory(
            at: vault.appendingPathComponent("Queries"), withIntermediateDirectories: true)
        try FileManager.default.createDirectory(
            at: vault.appendingPathComponent("Notes"), withIntermediateDirectories: true)
        try Data(
            #"""
            views:
              - type: table
                name: Search
                filters: 'file.matches("AND")'
                order:
                  - file.name
            """#.utf8
        ).write(to: vault.appendingPathComponent("Queries/Search.base"))
        try Data(
            #"""
            views:
              - type: table
                name: Nowhere
                filters: 'file.inFolder("Nowhere")'
                order:
                  - file.name
            """#.utf8
        ).write(to: vault.appendingPathComponent("Queries/Nowhere.base"))
        try Data("# Alpha\n".utf8)
            .write(to: vault.appendingPathComponent("Notes/Alpha.md"))

        let store = RecentVaultsStore(
            fileURL: tempDir.appendingPathComponent("recents-\(UUID().uuidString).json"))
        let state = AppState(recentsStore: store, externalOpener: { _ in true })
        state.openVault(at: vault)
        await state.scanTask?.value
        return state
    }

    /// The sentence the export says for a refusal, as `basesExportToSavePanel`
    /// builds it from the error `basesExportText` throws.
    private func exportRefusal(_ state: AppState, format: ExportFormat) async -> String? {
        do {
            _ = try await state.basesExportText(format: format)
            return nil
        } catch {
            return a11yRender(
                event: .basesViewExportFailed(detail: error.localizedDescription)
            ).text
        }
    }

    /// #2255: an export of a view the engine could not run is refused in the
    /// engine's words, CSV and Markdown alike, before any save panel, so no
    /// file is written. Before #2255 the Mac composed the header row alone and
    /// offered it to the save panel.
    func testAnExportOfAViewTheEngineFailedSaysItCouldNotBeExported() async throws {
        let state = try await makeAppState()
        state.openFile("Queries/Search.base", target: .currentTab)
        XCTAssertEqual(
            state.baseDocument(for: "Queries/Search.base").result?.viewError, Self.refused,
            "premise: the engine could not run the view")

        for format in [ExportFormat.csv, ExportFormat.markdown] {
            let spoken = await exportRefusal(state, format: format)
            XCTAssertEqual(
                spoken, "Base view could not be exported: \(Self.refused)", "\(format)")
        }
    }

    /// #2255: Copy as Markdown of a view the engine could not run says the
    /// copy failed in the engine's words, and leaves the pasteboard as it was:
    /// its change count, which every write to the pasteboard moves, is the
    /// same after the copy. Before #2255 the copy put the header row alone on
    /// the pasteboard and said "Copied base view as Markdown."
    func testACopyOfAViewTheEngineFailedSaysItCouldNotBeCopied() async throws {
        let state = try await makeAppState()
        state.openFile("Queries/Search.base", target: .currentTab)
        let pasteboard = NSPasteboard.general.changeCount

        let copied = await state.basesCopyViewAsMarkdown(includeQuickFilter: true)?.value

        XCTAssertNil(copied, "a view the engine could not run was copied")
        XCTAssertEqual(
            state.lastBaseActionAnnouncement,
            "Base view could not be copied: \(Self.refused)")
        XCTAssertEqual(
            NSPasteboard.general.changeCount, pasteboard, "the refused copy wrote the pasteboard")
    }

    /// #2255: the detail VoiceOver gets for a refused export and a refused
    /// copy is core's words (`vaultErrorDetail`), never a binding error's
    /// `localizedDescription`, which is its reflected form with its type and
    /// field names (plan 47 CB-45c, Call D).
    func testARefusedExportOrCopySpeaksCoresWordsNotTheBindingsFields() async throws {
        let state = try await makeAppState()
        state.openFile("Queries/Search.base", target: .currentTab)

        let exported = await exportRefusal(state, format: .csv)
        _ = await state.basesCopyViewAsMarkdown(includeQuickFilter: true)?.value
        let copied = state.lastBaseActionAnnouncement

        for spoken in [exported, copied] {
            let text = try XCTUnwrap(spoken, "the refusal said nothing")
            XCTAssertFalse(text.contains("InvalidArgument"), text)
            XCTAssertFalse(text.contains("message:"), text)
            XCTAssertTrue(text.hasSuffix(": \(Self.refused)"), text)
        }
    }

    /// #2255, a guard: a view the engine ran that matches no note is not a
    /// failure. It composes its header row alone, which the save panel is
    /// then handed, and "Exported base view." follows the panel, as before.
    func testAnExportOfAViewWithNoRowsSaysExported() async throws {
        let state = try await makeAppState()
        state.openFile("Queries/Nowhere.base", target: .currentTab)

        let csv = try await state.basesExportText(format: .csv)
        XCTAssertEqual(csv, "file.name\r\n")
        let markdown = try await state.basesExportText(format: .markdown)
        XCTAssertEqual(markdown, "| file.name |\n| --- |\n")
    }
}
