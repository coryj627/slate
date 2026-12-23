// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! #1077 contracts I2/I3/I4 (Phases 1–2): every mutation target binds to
//! the filesystem's stored spelling, so one physical file has ONE index
//! row, ONE marker key, and ONE epoch row — and a create keeps the leaf
//! the user chose while taking its parent's stored spelling.
//!
//! Volume-probed, never assumed: the aliasing facts run only where the
//! volume actually aliases `notes/alpha.md` onto `Notes/Alpha.md` (NTFS,
//! APFS) and are vacuous on ext4. The probe is the filesystem itself,
//! not a platform cfg.

use super::common::*;
use super::*;

/// A scanned vault holding `Notes/Alpha.md`, or `None` on a volume that
/// does not alias `notes/alpha.md` onto it.
fn aliasing_vault() -> Option<(tempfile::TempDir, VaultSession)> {
    let (tmp, session) = make_vault(|provider| {
        provider.write_file("Notes/Alpha.md", b"# alpha\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    if !tmp.path().join("notes").join("alpha.md").is_file() {
        return None;
    }
    Some((tmp, session))
}

fn index_paths(session: &VaultSession, table: &str) -> Vec<String> {
    let conn = session.conn.lock().unwrap();
    let mut stmt = conn
        .prepare(&format!("SELECT path FROM {table} ORDER BY path"))
        .unwrap();
    let rows = stmt.query_map([], |row| row.get::<_, String>(0)).unwrap();
    rows.map(|row| row.unwrap()).collect()
}

fn strings(items: &[&str]) -> Vec<String> {
    items.iter().map(|item| item.to_string()).collect()
}

#[test]
fn a_save_through_an_alias_updates_the_stored_row_not_a_second_one() {
    let Some((tmp, session)) = aliasing_vault() else {
        return;
    };
    session
        .save_text("notes/alpha.md", "# alpha, edited\n", None)
        .unwrap();
    // ONE row, the stored spelling's — not a second one under the alias.
    assert_eq!(index_paths(&session, "files"), strings(&["Notes/Alpha.md"]));
    assert_eq!(
        std::fs::read_to_string(tmp.path().join("Notes").join("Alpha.md")).unwrap(),
        "# alpha, edited\n"
    );
    assert_eq!(
        session.read_text("Notes/Alpha.md").unwrap(),
        "# alpha, edited\n"
    );
}

#[test]
fn a_new_file_keeps_its_leaf_and_takes_its_parents_stored_spelling() {
    let Some((tmp, session)) = aliasing_vault() else {
        return;
    };
    session
        .save_text("notes/Fresh.md", "fresh\n", None)
        .unwrap();
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["Notes/Alpha.md", "Notes/Fresh.md"])
    );
    assert!(tmp.path().join("Notes").join("Fresh.md").is_file());

    // The create primitive agrees (I4): the leaf the user chose — beyond
    // ASCII, untouched — under the parent's stored spelling.
    session
        .create_exclusive("notes/\u{00c4}rger.md", "\u{00e4}\n")
        .unwrap();
    assert!(index_paths(&session, "files").contains(&"Notes/\u{00c4}rger.md".to_string()));
    // A create through an alias of an EXISTING file is still refused.
    assert!(matches!(
        session.create_exclusive("notes/alpha.md", "x"),
        Err(VaultError::DestinationExists { .. })
    ));
}

#[test]
fn a_folder_created_through_an_alias_parent_binds_the_parents_stored_spelling() {
    let Some((tmp, session)) = aliasing_vault() else {
        return;
    };
    session.create_folder("notes/Sub").unwrap();
    assert_eq!(
        index_paths(&session, "dirs"),
        strings(&["Notes", "Notes/Sub"])
    );
    assert!(tmp.path().join("Notes").join("Sub").is_dir());
}

#[test]
fn a_delete_through_an_alias_removes_the_stored_row() {
    let Some((tmp, session)) = aliasing_vault() else {
        return;
    };
    session.delete_file("notes/alpha.md").unwrap();
    assert!(index_paths(&session, "files").is_empty());
    assert!(!tmp.path().join("Notes").join("Alpha.md").exists());
}

#[test]
fn a_rename_through_an_alias_source_reports_and_indexes_the_stored_spelling() {
    let Some((tmp, session)) = aliasing_vault() else {
        return;
    };
    let report = session.rename_file("notes/alpha.md", "Beta.md").unwrap();
    // The report carries the truth: the stored source spelling, and the
    // destination under the parent's stored spelling with its leaf
    // verbatim (I4).
    assert_eq!(
        report.moved,
        vec![("Notes/Alpha.md".to_string(), "Notes/Beta.md".to_string())]
    );
    assert_eq!(index_paths(&session, "files"), strings(&["Notes/Beta.md"]));
    assert!(tmp.path().join("Notes").join("Beta.md").is_file());
}

#[test]
fn a_folder_rename_through_an_alias_source_binds_the_stored_spelling() {
    let Some((tmp, session)) = aliasing_vault() else {
        return;
    };
    let report = session.rename_folder("notes", "Archive").unwrap();
    assert_eq!(
        report.moved,
        vec![("Notes/Alpha.md".to_string(), "Archive/Alpha.md".to_string())]
    );
    assert_eq!(index_paths(&session, "dirs"), strings(&["Archive"]));
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["Archive/Alpha.md"])
    );
    assert!(tmp.path().join("Archive").join("Alpha.md").is_file());
}

#[test]
fn a_delete_of_a_folder_through_an_alias_removes_the_stored_subtree() {
    let Some((tmp, session)) = aliasing_vault() else {
        return;
    };
    session.delete_folder("notes").unwrap();
    assert!(index_paths(&session, "dirs").is_empty());
    assert!(index_paths(&session, "files").is_empty());
    assert!(!tmp.path().join("Notes").exists());
}

/// Phase 2 (I3): the durable write-intent marker is keyed by the stored
/// spelling, so a marker planted through one spelling is found — and
/// cleared — through any alias. Stranded deliberately with the
/// pre-write + intent-clear seams (the tasks-module precedent) so the
/// key is observable.
#[test]
fn a_marker_planted_through_an_alias_is_keyed_by_the_stored_spelling() {
    let mut _env = fault_guard();
    let Some((_tmp, session)) = aliasing_vault() else {
        return;
    };
    // The pre-write seam sits inside the compare-and-swap read, so the
    // faulted save must carry an expected hash (the tasks precedent);
    // take it from a plain save through the stored spelling.
    let current_hash = session
        .save_text(
            "Notes/Alpha.md",
            "# alpha
",
            None,
        )
        .unwrap()
        .new_content_hash;
    // The trigger matches BOTH spellings, so it cannot itself decide the
    // outcome.
    _env.set("SLATE_TEST_FAULT_PRE_WRITE", "lpha.md");
    _env.set("SLATE_TEST_FAULT_INTENT_CLEAR", "lpha.md");
    let result = session.save_text(
        "notes/alpha.md",
        "# edited
",
        Some(&current_hash),
    );
    _env.clear("SLATE_TEST_FAULT_INTENT_CLEAR");
    _env.clear("SLATE_TEST_FAULT_PRE_WRITE");
    assert!(result.is_err(), "the pre-write fault refuses the save");
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["Notes/Alpha.md"]),
        "the stranded marker is keyed by the stored spelling, not the alias the save came through"
    );
}

// ---- Phase 3: the collision gate (contract I5) and the case-only rename (I4) ----

/// I5: the gate is a PORTABILITY guard — it runs on EVERY volume, so these
/// refusals hold on ext4 too (deliberately not volume-probed).
#[test]
fn the_gate_refuses_a_collision_beyond_ascii() {
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("\u{00c4}rger.md", b"a").unwrap(); // Ärger
        provider.create_dir("\u{00dc}bung").unwrap(); // Übung
        provider.write_file("caf\u{00e9}.md", b"c").unwrap(); // NFC
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    // Case beyond ASCII — the pair the old lower() gate could not see.
    assert!(matches!(
        session.create_exclusive("\u{00e4}rger.md", "x"),
        Err(VaultError::DestinationExists { path }) if path == "\u{00c4}rger.md"
    ));
    assert!(matches!(
        session.create_folder("\u{00fc}bung"),
        Err(VaultError::DestinationExists { path }) if path == "\u{00dc}bung"
    ));
    // Normalization: NFD beside NFC is one name on APFS.
    assert!(matches!(
        session.create_exclusive("cafe\u{0301}.md", "x"),
        Err(VaultError::DestinationExists { path }) if path == "caf\u{00e9}.md"
    ));
}

/// I5: kanji, kana, and width are NOT folded — the gate leaves them alone
/// (finding 1: no case to fold; NFC keeps full-width distinct, as the
/// volumes do).
#[test]
fn the_gate_leaves_cjk_and_width_alone() {
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("\u{65e5}\u{672c}.md", b"a").unwrap(); // 日本
        provider.write_file("ABC.md", b"b").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    session
        .create_exclusive("\u{65e5}\u{672c}\u{8a9e}.md", "x") // 日本語
        .unwrap();
    session
        .create_exclusive("\u{ff21}\u{ff22}\u{ff23}.md", "x") // ＡＢＣ
        .unwrap();
}

/// I4: the case-only rename BECOMES expressible — file and folder — and
/// moves the row; a rename onto a DIFFERENT file's alias stays refused.
/// Holds on every volume (on a case-sensitive one it is simply a rename).
#[test]
fn a_case_only_rename_succeeds_and_moves_the_row() {
    let (tmp, session) = make_vault(|provider| {
        provider.write_file("A.md", b"a").unwrap();
        provider.write_file("B.md", b"b").unwrap();
        provider.create_dir("Docs").unwrap();
        provider.write_file("Docs/Note.md", b"n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let report = session.rename_file("A.md", "a.md").unwrap();
    assert_eq!(report.moved, vec![("A.md".to_string(), "a.md".to_string())]);
    let report = session.rename_folder("Docs", "docs").unwrap();
    assert!(
        report
            .moved
            .contains(&("Docs/Note.md".to_string(), "docs/Note.md".to_string())),
        "{:?}",
        report.moved
    );
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["B.md", "a.md", "docs/Note.md"])
    );
    assert_eq!(index_paths(&session, "dirs"), strings(&["docs"]));

    // The directory entries carry the new spelling.
    let names: Vec<String> = std::fs::read_dir(tmp.path())
        .unwrap()
        .map(|entry| entry.unwrap().file_name().to_string_lossy().into_owned())
        .filter(|name| name != ".slate")
        .collect();
    assert!(names.contains(&"a.md".to_string()), "{names:?}");
    assert!(names.contains(&"docs".to_string()), "{names:?}");
    assert!(!names.contains(&"A.md".to_string()), "{names:?}");
    assert!(!names.contains(&"Docs".to_string()), "{names:?}");

    // Onto a DIFFERENT file's alias: refused, and nothing moved.
    assert!(matches!(
        session.rename_file("a.md", "b.md"),
        Err(VaultError::DestinationExists { path }) if path == "B.md"
    ));
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["B.md", "a.md", "docs/Note.md"])
    );
}

/// I4 for the folder+note pair: `rename_folder_with_note` renames the
/// folder AND its same-named note, and a case-only rename of both is legal
/// (the collision probe finds the old note's own row).
#[test]
fn a_case_only_folder_note_rename_succeeds() {
    let (_tmp, session) = make_vault(|provider| {
        provider.create_dir("Docs").unwrap();
        provider.write_file("Docs/Docs.md", b"n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let report = session.rename_folder_with_note("Docs", "docs").unwrap();
    assert!(
        report
            .moved
            .contains(&("Docs/Docs.md".to_string(), "docs/docs.md".to_string())),
        "{:?}",
        report.moved
    );
    assert_eq!(index_paths(&session, "files"), strings(&["docs/docs.md"]));
    assert_eq!(index_paths(&session, "dirs"), strings(&["docs"]));
}

// ---- Plan 47 CB-13 (#1727, CD7): a case-only rename the volume ignored ----

/// The owner's sentence for a case-only rename the volume did not apply
/// (CD7), written out here and not read from the product, so this file is a
/// golden against core's copy.
#[cfg(windows)]
fn case_only_refusal(stored: &str, requested: &str) -> String {
    format!(
        "This drive keeps the capitalization a file was created with, so {stored} was not renamed to {requested}."
    )
}

/// The names in a folder of the vault, `.slate` aside, sorted. A listing,
/// because an existence check is case-blind on an aliasing volume.
#[cfg(windows)]
fn root_listing(root: &std::path::Path) -> Vec<String> {
    let mut names: Vec<String> = std::fs::read_dir(root)
        .unwrap()
        .map(|entry| entry.unwrap().file_name().to_string_lossy().into_owned())
        .filter(|name| name != ".slate")
        .collect();
    names.sort();
    names
}

/// #1727: FAT32 and exFAT have been seen to report a case-only rename as
/// done and keep the old spelling. The seam stands in for such a volume on
/// NTFS: the rename is refused in the owner's sentence, for a file and for a
/// folder with its note, and the index, the other note's link and the
/// volume's own names stay as they were. With the seam off both renames
/// succeed.
#[cfg(windows)]
#[test]
fn a_case_only_rename_the_volume_ignored_is_refused_and_nothing_else_changes() {
    let mut env = fault_guard();
    let (tmp, session) = make_vault(|provider| {
        provider.write_file("Note.md", b"- [ ] note\n").unwrap();
        provider.write_file("Other.md", b"[[Note]]\n").unwrap();
        provider.create_dir("Docs").unwrap();
        provider
            .write_file("Docs/Docs.md", b"- [ ] docs\n")
            .unwrap();
        provider
            .write_file("Docs/Inner.md", b"- [ ] inner\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let files_before = strings(&["Docs/Docs.md", "Docs/Inner.md", "Note.md", "Other.md"]);
    assert_eq!(index_paths(&session, "files"), files_before);
    assert_eq!(index_paths(&session, "dirs"), strings(&["Docs"]));

    // The seam matches a provider by a substring of its root path: this
    // vault's own temporary folder name, which no other vault has.
    let vault_name = tmp
        .path()
        .file_name()
        .unwrap()
        .to_string_lossy()
        .into_owned();
    env.set("SLATE_TEST_CASE_ONLY_RENAME_IGNORED", &vault_name);
    let renamed_names = ["Note.md", "note.md", "Docs", "docs"];
    for path in renamed_names {
        assert!(
            !session.provider.is_own_echo(path),
            "premise: nothing has recorded {path} as this provider's echo"
        );
    }

    let error = session
        .rename_file("Note.md", "note.md")
        .expect_err("a case-only rename the volume ignored is refused, not reported as done");
    assert!(
        matches!(
            &error,
            VaultError::InvalidArgument { message }
                if *message == case_only_refusal("Note.md", "note.md")
        ),
        "{error:?}"
    );
    let error = session
        .rename_folder_with_note("Docs", "docs")
        .expect_err("a folder's case-only rename the volume ignored is refused too");
    assert!(
        matches!(
            &error,
            VaultError::InvalidArgument { message }
                if *message == case_only_refusal("Docs", "docs")
        ),
        "{error:?}"
    );

    // A refused rename is a failed mutation and records no echo: neither
    // spelling is this provider's own afterwards. An echo recorded here
    // would take the entry's current state for Slate's own, and an outside
    // edit whose event was still pending would be dropped with it
    // (`watch::an_outside_edit_pending_at_a_refused_case_only_rename_still_calls_back`).
    for path in renamed_names {
        assert!(
            !session.provider.is_own_echo(path),
            "{path} was recorded as this provider's echo by a refusal"
        );
    }

    // Nothing else changed: the rows, the other note's link, the names.
    assert_eq!(index_paths(&session, "files"), files_before);
    assert_eq!(index_paths(&session, "dirs"), strings(&["Docs"]));
    assert_eq!(
        std::fs::read_to_string(tmp.path().join("Other.md")).unwrap(),
        "[[Note]]\n"
    );
    assert_eq!(
        root_listing(tmp.path()),
        strings(&["Docs", "Note.md", "Other.md"])
    );
    assert_eq!(
        root_listing(&tmp.path().join("Docs")),
        strings(&["Docs.md", "Inner.md"])
    );

    // Each refusal left its markers under both spellings: for the note, and
    // for each file in the folder. The next vault-wide task query settles
    // them under the spelling the volume stores (#1975), so each task is
    // returned once, the rows are the old paths and nothing else, and no
    // marker is left.
    assert_eq!(
        vault_tasks(&session),
        strings(&[
            "Docs/Docs.md: docs",
            "Docs/Inner.md: inner",
            "Note.md: note"
        ])
    );
    let files = index_paths(&session, "files");
    assert_eq!(files, files_before);
    assert!(
        !files
            .iter()
            .any(|path| path == "note.md" || path.starts_with("docs/")),
        "a row stands under a spelling the volume does not store: {files:?}"
    );
    assert_eq!(index_paths(&session, "dirs"), strings(&["Docs"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());

    // With the seam off the volume applies the rename and core reports it.
    env.clear("SLATE_TEST_CASE_ONLY_RENAME_IGNORED");
    let report = session.rename_file("Note.md", "note.md").unwrap();
    assert_eq!(
        report.moved,
        vec![("Note.md".to_string(), "note.md".to_string())]
    );
    let report = session.rename_folder_with_note("Docs", "docs").unwrap();
    assert!(
        report
            .moved
            .contains(&("Docs/Docs.md".to_string(), "docs/docs.md".to_string())),
        "{:?}",
        report.moved
    );
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["Other.md", "docs/Inner.md", "docs/docs.md", "note.md"])
    );
    assert_eq!(index_paths(&session, "dirs"), strings(&["docs"]));
    assert_eq!(
        root_listing(tmp.path()),
        strings(&["Other.md", "docs", "note.md"])
    );
}

// ---- #1975: a marker under an alias spelling adds no second row (I3) ----

/// Contract 32 I3 after a case-only rename (found by plan 47 CB-13's step
/// 0, #1975): the rename plants a marker under each spelling, and the next
/// vault-wide task query sweeps them. One file keeps one row, under the
/// spelling the volume holds, and no marker is left.
#[test]
fn a_case_only_rename_leaves_one_row_after_the_next_task_query() {
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("A.md", b"- [ ] one\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    session.rename_file("A.md", "a.md").unwrap();
    bind_history(&session, "a.md", "kept-1975");

    session
        .tasks_in_vault(crate::TaskFilter::default(), Paging::first(10))
        .unwrap();

    assert_eq!(index_paths(&session, "files"), strings(&["a.md"]));
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        Vec::<String>::new()
    );
    // The row is the note's own, read again in place: the sweep removes a
    // row only under a spelling the volume does not store.
    assert_eq!(
        history_binding(&session, "a.md").as_deref(),
        Some("kept-1975")
    );
}

/// Gives the `files` row under `path` a history binding. A read of the note
/// updates the row in place and keeps the binding; a row that was removed
/// and inserted again has none, whatever id it was given.
fn bind_history(session: &VaultSession, path: &str, name: &str) {
    let conn = session.conn.lock().unwrap();
    let changed = conn
        .execute(
            "UPDATE files SET oplog_name = ?2 WHERE path = ?1",
            rusqlite::params![path, name],
        )
        .unwrap();
    assert_eq!(changed, 1, "premise: a row stands under {path}");
}

/// The history binding of the `files` row under `path`.
fn history_binding(session: &VaultSession, path: &str) -> Option<String> {
    let conn = session.conn.lock().unwrap();
    conn.query_row(
        "SELECT oplog_name FROM files WHERE path = ?1",
        rusqlite::params![path],
        |row| row.get(0),
    )
    .unwrap()
}

/// The same after a case-only rename that failed (#1975): a holder that
/// shares no deletion refuses the rename's own open after both markers are
/// planted. The next vault-wide task query leaves the one row under the old
/// spelling and no marker.
#[cfg(windows)]
#[test]
fn a_failed_case_only_rename_leaves_one_row_after_the_next_task_query() {
    use std::os::windows::fs::OpenOptionsExt as _;
    use windows_sys::Win32::Storage::FileSystem::{FILE_SHARE_READ, FILE_SHARE_WRITE};

    let (tmp, session) = make_vault(|provider| {
        provider.write_file("A.md", b"- [ ] one\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let holder = std::fs::OpenOptions::new()
        .read(true)
        .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE)
        .open(tmp.path().join("A.md"))
        .unwrap();
    let outcome = session.rename_file("A.md", "a.md");
    drop(holder);
    assert!(
        outcome.is_err(),
        "premise: the holder refuses the rename: {outcome:?}"
    );
    assert_eq!(root_listing(tmp.path()), strings(&["A.md"]));
    let recorder = ChangeRecorder::on(&session);

    session
        .tasks_in_vault(crate::TaskFilter::default(), Paging::first(10))
        .unwrap();

    assert_eq!(index_paths(&session, "files"), strings(&["A.md"]));
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        Vec::<String>::new()
    );
    // A host hears the note read again, once, under the spelling it kept,
    // and nothing for the spelling that was asked for.
    assert_eq!(recorder.take(), strings(&["Modified A.md"]));
}

/// The vault-wide task list as `path: text`, in the order the query gives.
fn vault_tasks(session: &VaultSession) -> Vec<String> {
    session
        .tasks_in_vault(crate::TaskFilter::default(), Paging::first(50))
        .unwrap()
        .items
        .into_iter()
        .map(|task| format!("{}: {}", task.path, task.task.text))
        .collect()
}

fn no_markers() -> Vec<String> {
    Vec::new()
}

/// A marker as a mover or a writer leaves one: held, as a move plants it
/// before the kernel call, or aged, as a move leaves it when it lands.
fn plant_marker(session: &VaultSession, path: &str, held: bool) {
    let created_ms = if held {
        VaultSession::HELD_MOVE_MARKER_MS
    } else {
        1
    };
    let conn = session.conn.lock().unwrap();
    conn.execute(
        "INSERT INTO text_write_intents(path, created_ms, token, registered_epoch)
         VALUES (?1, ?2, ?3, COALESCE((SELECT index_epoch FROM files WHERE path = ?1), 0))",
        rusqlite::params![path, created_ms, fresh_intent_token()],
    )
    .unwrap();
}

/// A marker with a token and a registration epoch the fact chooses.
fn plant_marker_as(session: &VaultSession, path: &str, token: i64, held: bool, epoch: i64) {
    let created_ms = if held {
        VaultSession::HELD_MOVE_MARKER_MS
    } else {
        1
    };
    let conn = session.conn.lock().unwrap();
    conn.execute(
        "INSERT INTO text_write_intents(path, created_ms, token, registered_epoch)
         VALUES (?1, ?2, ?3, ?4)",
        rusqlite::params![path, created_ms, token, epoch],
    )
    .unwrap();
}

/// Every marker as (path, token, held, registered epoch), by path and token.
fn marker_rows(session: &VaultSession) -> Vec<(String, i64, bool, i64)> {
    let conn = session.conn.lock().unwrap();
    let mut stmt = conn
        .prepare(
            "SELECT path, token, created_ms, registered_epoch FROM text_write_intents
             ORDER BY path, token",
        )
        .unwrap();
    let rows = stmt
        .query_map([], |row| {
            Ok((
                row.get::<_, String>(0)?,
                row.get::<_, i64>(1)?,
                row.get::<_, i64>(2)? == VaultSession::HELD_MOVE_MARKER_MS,
                row.get::<_, i64>(3)?,
            ))
        })
        .unwrap();
    rows.map(|row| row.unwrap()).collect()
}

/// Records every file-change notification, in the order it arrives.
#[derive(Default)]
struct ChangeRecorder {
    changes: std::sync::Mutex<Vec<FileChangeEvent>>,
}

impl VaultEventListener for ChangeRecorder {
    fn on_error(&self, _code: EventErrorCode, _path: String, _message: String) {}
    fn on_file_change(&self, event: FileChangeEvent) {
        self.changes.lock().unwrap().push(event);
    }
}

impl ChangeRecorder {
    fn on(session: &VaultSession) -> Arc<ChangeRecorder> {
        let recorder = Arc::new(ChangeRecorder::default());
        session.register_event_listener(recorder.clone());
        recorder
    }

    /// The notifications so far as `Kind path`, or `Kind path <- previous`
    /// for one that carries a previous path, taken out of the record.
    fn take(&self) -> Vec<String> {
        self.changes
            .lock()
            .unwrap()
            .drain(..)
            .map(|event| match event.previous_path {
                Some(previous) => format!("{:?} {} <- {previous}", event.kind, event.path),
                None => format!("{:?} {}", event.kind, event.path),
            })
            .collect()
    }
}

/// A second `files` row for `stored` under `alias`, with its task rows, as
/// the sweep wrote one before #1975 was fixed.
fn plant_alias_row(session: &VaultSession, stored: &str, alias: &str) {
    let conn = session.conn.lock().unwrap();
    let columns = |table: &str, skip: &[&str]| -> Vec<String> {
        let mut stmt = conn
            .prepare(&format!("SELECT name FROM pragma_table_info('{table}')"))
            .unwrap();
        let names = stmt.query_map([], |row| row.get::<_, String>(0)).unwrap();
        names
            .map(|name| name.unwrap())
            .filter(|name| !skip.contains(&name.as_str()))
            .collect()
    };
    let file_columns = columns("files", &["id", "path", "name"]).join(", ");
    conn.execute(
        &format!(
            "INSERT INTO files (path, name, {file_columns})
             SELECT ?1, ?2, {file_columns} FROM files WHERE path = ?3"
        ),
        rusqlite::params![alias, leaf_name(alias), stored],
    )
    .unwrap();
    let task_columns = columns("tasks", &["file_id"]).join(", ");
    conn.execute(
        &format!(
            "INSERT INTO tasks (file_id, {task_columns})
             SELECT (SELECT id FROM files WHERE path = ?1), {task_columns}
             FROM tasks WHERE file_id = (SELECT id FROM files WHERE path = ?2)"
        ),
        rusqlite::params![alias, stored],
    )
    .unwrap();
}

/// A folder's case-only rename plants one marker pair for each file in it.
/// After the next vault-wide task query each file keeps one row, each task
/// is listed once, and no marker is left. A host hears each note read
/// again, once, under the spelling the volume holds, and nothing for the
/// old names, on every volume. Where the volume keeps case the rename was a
/// plain one: the old names name no file and no row, and a repair that
/// finds neither announces nothing (#1683; before it, they were reported
/// deleted first).
#[test]
fn a_folders_case_only_rename_leaves_one_row_for_each_file_after_the_next_task_query() {
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("Docs/Note.md", b"- [ ] one\n").unwrap();
        provider
            .write_file("Docs/Sub/Inner.md", b"- [ ] two\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    session.rename_folder("Docs", "docs").unwrap();
    let recorder = ChangeRecorder::on(&session);

    let mut tasks = vault_tasks(&session);
    assert_eq!(
        recorder.take(),
        strings(&["Modified docs/Note.md", "Modified docs/Sub/Inner.md"])
    );
    tasks.sort();
    assert_eq!(
        tasks,
        strings(&["docs/Note.md: one", "docs/Sub/Inner.md: two"])
    );
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["docs/Note.md", "docs/Sub/Inner.md"])
    );
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// The same after a folder's case-only rename that failed: a holder on one
/// file inside refuses the folder's rename after every marker is planted.
#[cfg(windows)]
#[test]
fn a_folders_failed_case_only_rename_leaves_one_row_for_each_file_after_the_next_task_query() {
    use std::os::windows::fs::OpenOptionsExt as _;
    use windows_sys::Win32::Storage::FileSystem::{FILE_SHARE_READ, FILE_SHARE_WRITE};

    let (tmp, session) = make_vault(|provider| {
        provider.write_file("Docs/Note.md", b"- [ ] one\n").unwrap();
        provider.write_file("Docs/Two.md", b"- [ ] two\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let holder = std::fs::OpenOptions::new()
        .read(true)
        .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE)
        .open(tmp.path().join("Docs").join("Note.md"))
        .unwrap();
    let outcome = session.rename_folder("Docs", "docs");
    drop(holder);
    assert!(
        outcome.is_err(),
        "premise: the holder refuses the folder's rename: {outcome:?}"
    );
    assert_eq!(root_listing(tmp.path()), strings(&["Docs"]));

    let mut tasks = vault_tasks(&session);
    tasks.sort();
    assert_eq!(tasks, strings(&["Docs/Note.md: one", "Docs/Two.md: two"]));
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["Docs/Note.md", "Docs/Two.md"])
    );
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// A folder renamed with its note makes two hops, so the note has markers
/// under three spellings. It keeps one row.
#[test]
fn a_case_only_folder_note_rename_leaves_one_row_after_the_next_task_query() {
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("Docs/Docs.md", b"- [ ] one\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    session.rename_folder_with_note("Docs", "docs").unwrap();

    assert_eq!(vault_tasks(&session), strings(&["docs/docs.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["docs/docs.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// Undo is the same rename the other way, with its own marker pair.
#[test]
fn an_undone_case_only_rename_leaves_one_row_after_the_next_task_query() {
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("A.md", b"- [ ] one\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let report = session.rename_file("A.md", "a.md").unwrap();
    session.undo_structural(report.op_id).unwrap();

    assert_eq!(vault_tasks(&session), strings(&["A.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["A.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// A task query between a case-only rename and its undo leaves the undo
/// working. Before #1975 was fixed the query's second row made the undo's
/// index update fail on the path's uniqueness, as a database error.
#[test]
fn a_case_only_rename_is_undone_after_a_task_query() {
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("A.md", b"- [ ] one\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let report = session.rename_file("A.md", "a.md").unwrap();
    vault_tasks(&session);

    let undone = session.undo_structural(report.op_id);
    assert!(undone.is_ok(), "the undo is refused: {undone:?}");

    assert_eq!(vault_tasks(&session), strings(&["A.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["A.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// A mover that stopped after the volume applied its case-only rename and
/// before its index commit leaves the row under the old spelling and a held
/// marker under each. The next task query's sweep leaves one row, under the
/// spelling the volume holds.
#[test]
fn a_case_only_rename_the_volume_applied_and_the_index_never_recorded_leaves_one_row() {
    let (tmp, session) = make_vault(|provider| {
        provider.write_file("A.md", b"- [ ] one\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    plant_marker(&session, "A.md", true);
    plant_marker(&session, "a.md", true);
    std::fs::rename(tmp.path().join("A.md"), tmp.path().join("a.md")).unwrap();

    assert_eq!(vault_tasks(&session), strings(&["a.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["a.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// One note's task list, asked for under the spelling the note had before
/// a case-only rename, sweeps that spelling's marker alone. It adds no row.
#[test]
fn a_notes_tasks_asked_for_under_its_old_spelling_add_no_row() {
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("A.md", b"- [ ] one\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    session.rename_file("A.md", "a.md").unwrap();

    session.tasks_for_file("A.md").unwrap();

    assert_eq!(index_paths(&session, "files"), strings(&["a.md"]));
}

/// The sweep after a case-only rename tells a host that the note changed,
/// once, under the spelling the volume holds, and nothing else, on every
/// volume. On a volume that keeps case the rename was a plain one: the old
/// name names no file and no row, and a repair that finds neither announces
/// nothing (#1683; before it, the sweep reported the old name deleted
/// first).
#[test]
fn the_sweep_after_a_case_only_rename_reports_the_stored_spelling_once() {
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("A.md", b"- [ ] one\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    session.rename_file("A.md", "a.md").unwrap();
    let recorder = ChangeRecorder::on(&session);

    vault_tasks(&session);

    assert_eq!(recorder.take(), strings(&["Modified a.md"]));
}

/// A provider that stands in for an aliasing volume on any platform: one
/// alias spelling reaches the file stored under another. It can also fail
/// the stored-spelling lookup for one path, as an unreachable volume does,
/// answer the alias's next lookups from a list a fact gives it, as a volume
/// another process is renaming on does, and it counts the lookups it is
/// asked for.
struct OneAliasProvider {
    inner: FsVaultProvider,
    alias: &'static str,
    stored: &'static str,
    lookup_fails_for: std::sync::Mutex<Option<&'static str>>,
    alias_answers: std::sync::Mutex<std::collections::VecDeque<&'static str>>,
    lookups: std::sync::atomic::AtomicUsize,
    /// The paths `canonical_path` was asked for, in order.
    #[cfg_attr(not(windows), allow(dead_code))]
    looked_up: std::sync::Mutex<Vec<String>>,
    /// A path whose kind `mutation_path_kind` cannot read: with `true` the
    /// read fails, with `false` it answers nothing.
    kind_unread_for: std::sync::Mutex<Option<(&'static str, bool)>>,
}

/// In `alias_answers`: this lookup fails, as a read of an unreachable
/// volume does.
const LOOKUP_FAILS: &str = "\0fails";

impl OneAliasProvider {
    fn through<'a>(&self, relative: &'a str) -> &'a str {
        if relative == self.alias {
            self.stored
        } else {
            relative
        }
    }

    /// `relative` spelled under the stored folders, for a path other than
    /// the alias that lies under one or more of the alias's folders: the
    /// longest run of the alias's folders it starts with takes the stored
    /// path's spelling of those folders.
    fn under_alias_folders(&self, relative: &str) -> Option<String> {
        if relative == self.alias {
            return None;
        }
        let alias_parts: Vec<&str> = self.alias.split('/').collect();
        let parts: Vec<&str> = relative.split('/').collect();
        let shared = alias_parts[..alias_parts.len() - 1]
            .iter()
            .zip(&parts[..parts.len() - 1])
            .take_while(|(alias_part, part)| alias_part == part)
            .count();
        if shared == 0 {
            return None;
        }
        let mut spelled: Vec<&str> = self.stored.split('/').take(shared).collect();
        spelled.extend(&parts[shared..]);
        Some(spelled.join("/"))
    }
}

impl VaultProvider for OneAliasProvider {
    fn list_dir(&self, relative: &str) -> Result<Vec<crate::DirEntry>, VaultError> {
        self.inner.list_dir(relative)
    }
    fn read_file(&self, relative: &str) -> Result<Vec<u8>, VaultError> {
        self.inner.read_file(self.through(relative))
    }
    fn read_file_with_cap(&self, relative: &str, max_bytes: u64) -> Result<Vec<u8>, VaultError> {
        self.inner
            .read_file_with_cap(self.through(relative), max_bytes)
    }
    fn read_in_vault_with_cap(
        &self,
        relative: &str,
        max_bytes: u64,
    ) -> Result<Vec<u8>, VaultError> {
        self.inner
            .read_in_vault_with_cap(self.through(relative), max_bytes)
    }
    fn write_file(&self, relative: &str, contents: &[u8]) -> Result<(), VaultError> {
        self.inner.write_file(self.through(relative), contents)
    }
    fn delete(&self, relative: &str) -> Result<(), VaultError> {
        self.inner.delete(self.through(relative))
    }
    fn rename(&self, from: &str, to: &str) -> Result<(), VaultError> {
        self.inner.rename(from, to)
    }
    fn create_dir(&self, relative: &str) -> Result<(), VaultError> {
        self.inner.create_dir(relative)
    }
    fn stat(&self, relative: &str) -> Result<crate::FileStat, VaultError> {
        self.inner.stat(self.through(relative))
    }
    fn mutation_path_kind(&self, path: &str) -> Result<Option<EntryKind>, VaultError> {
        match *self.kind_unread_for.lock().unwrap() {
            Some((unread, true)) if unread == path => {
                return Err(VaultError::Io(std::io::Error::other(
                    "test: the kind cannot be read",
                )));
            }
            Some((unread, false)) if unread == path => return Ok(None),
            _ => {}
        }
        self.inner.mutation_path_kind(self.through(path))
    }
    fn mutation_path_exists(&self, path: &str) -> Result<bool, VaultError> {
        self.inner.mutation_path_exists(self.through(path))
    }
    fn canonical_path(&self, path: &str) -> Result<Option<String>, VaultError> {
        self.lookups
            .fetch_add(1, std::sync::atomic::Ordering::SeqCst);
        self.looked_up.lock().unwrap().push(path.to_string());
        if *self.lookup_fails_for.lock().unwrap() == Some(path) {
            return Err(VaultError::Io(std::io::Error::other(
                "test: the stored spelling cannot be read",
            )));
        }
        // A volume that aliases a path aliases its folders too: a folder of
        // the alias answers with the stored path's folder at its depth.
        if self.alias.len() > path.len()
            && self.alias.starts_with(path)
            && self.alias.as_bytes()[path.len()] == b'/'
        {
            let depth = path.split('/').count();
            let folder: Vec<&str> = self.stored.split('/').take(depth).collect();
            return Ok(Some(folder.join("/")));
        }
        if path == self.alias
            && let Some(answer) = self.alias_answers.lock().unwrap().pop_front()
        {
            if answer == LOOKUP_FAILS {
                return Err(VaultError::Io(std::io::Error::other(
                    "test: the stored spelling cannot be read",
                )));
            }
            return Ok(Some(answer.to_string()));
        }
        // A path beneath those folders answers under the stored folders too,
        // as a sibling of the alias does on a volume that folds case,
        // whatever the volume the test runs on does.
        if let Some(spelled) = self.under_alias_folders(path) {
            return self.inner.canonical_path(&spelled);
        }
        self.inner.canonical_path(self.through(path))
    }
    fn watch(
        &self,
        sink: Arc<dyn crate::FileEventSink>,
    ) -> Result<Option<crate::WatchHandle>, VaultError> {
        self.inner.watch(sink)
    }
}

/// A scanned vault that stores `stored.md`, on a provider that also reaches
/// it as `ALIAS.md`.
fn one_alias_vault() -> (tempfile::TempDir, Arc<OneAliasProvider>, VaultSession) {
    one_alias_vault_named("stored.md", "ALIAS.md")
}

/// The same vault under names of the fact's own. A fact that sets a fault
/// variable needs them: a fault matches a path by substring in every
/// session of the test process.
fn one_alias_vault_named(
    stored: &'static str,
    alias: &'static str,
) -> (tempfile::TempDir, Arc<OneAliasProvider>, VaultSession) {
    let tmp = tempfile::tempdir().unwrap();
    std::fs::write(tmp.path().join(stored), b"- [ ] one\n").unwrap();
    let provider = Arc::new(OneAliasProvider {
        inner: FsVaultProvider::new(tmp.path().to_path_buf()),
        alias,
        stored,
        lookup_fails_for: std::sync::Mutex::new(None),
        alias_answers: std::sync::Mutex::new(std::collections::VecDeque::new()),
        lookups: std::sync::atomic::AtomicUsize::new(0),
        looked_up: std::sync::Mutex::new(Vec::new()),
        kind_unread_for: std::sync::Mutex::new(None),
    });
    let session = VaultSession::open(
        Arc::clone(&provider) as Arc<dyn VaultProvider>,
        SessionConfig::new(tmp.path().join(".slate")),
    )
    .unwrap();
    session.scan_initial(&CancelToken::new()).unwrap();
    assert_eq!(index_paths(&session, "files"), strings(&[stored]));
    (tmp, provider, session)
}

/// The rule itself, on every platform: a marker under a spelling the volume
/// resolves to a file stored under another spelling is settled by reading
/// the stored spelling. No row is added and the marker is cleared.
#[test]
fn a_marker_under_an_alias_is_settled_by_reading_the_stored_spelling() {
    let (_tmp, _provider, session) = one_alias_vault();
    plant_marker(&session, "ALIAS.md", false);

    assert_eq!(vault_tasks(&session), strings(&["stored.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// Write-intent INV2 at the bind step: a marker under an alias is never
/// cleared while the write it guards could still be unindexed. The file
/// holds bytes the index has not read. While the stored spelling cannot be
/// read, the marker stands (moved onto the stored spelling's key) and the
/// note serves no tasks, never the stale ones (INV4). The first read that
/// lands indexes the bytes and clears the marker with them.
#[test]
fn a_marker_under_an_alias_is_cleared_only_with_the_files_bytes_indexed() {
    let mut env = fault_guard();
    let (tmp, _provider, session) = one_alias_vault_named("indexed1975.md", "INDEXED1975.md");
    plant_marker(&session, "INDEXED1975.md", false);
    std::fs::write(tmp.path().join("indexed1975.md"), b"- [ ] one\n- [ ] two\n").unwrap();

    // The fault names the stored spelling alone (it matches by case).
    env.set("SLATE_TEST_FAULT_REINDEX", "indexed1975");
    assert_eq!(vault_tasks(&session), no_markers());
    assert_eq!(index_paths(&session, "files"), strings(&["indexed1975.md"]));
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["indexed1975.md"])
    );

    env.clear("SLATE_TEST_FAULT_REINDEX");
    assert_eq!(
        vault_tasks(&session),
        strings(&["indexed1975.md: one", "indexed1975.md: two"])
    );
    assert_eq!(index_paths(&session, "files"), strings(&["indexed1975.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// The move itself, with tokens on both keys. A held token and an aged
/// token under the alias, and under the stored spelling an aged token that
/// carries the held one's number. After the bind step every token stands
/// under the stored spelling: the shared number is one row and it is held
/// (the stronger of the two), and the aged token carries the stored row's
/// current epoch, so the quarantine cannot call it superseded by a read
/// that came before the move. The read is made to fail so the tokens can
/// be seen; once it lands they are all cleared.
#[test]
fn a_moved_marker_keeps_its_age_and_takes_the_stored_rows_epoch() {
    let mut env = fault_guard();
    let (_tmp, _provider, session) = one_alias_vault_named("moved1975.md", "MOVED1975.md");
    let stored_epoch: i64 = {
        let conn = session.conn.lock().unwrap();
        conn.query_row(
            "SELECT index_epoch FROM files WHERE path = 'moved1975.md'",
            [],
            |row| row.get(0),
        )
        .unwrap()
    };
    assert!(
        stored_epoch > 0,
        "premise: the scan stamped the stored row's epoch"
    );
    // An aged token registered before the stored row's last full read: on
    // its old epoch the quarantine would delete it without a read.
    plant_marker_as(&session, "MOVED1975.md", 11, false, 0);
    plant_marker_as(&session, "MOVED1975.md", 22, true, 0);
    plant_marker_as(&session, "moved1975.md", 22, false, 0);

    env.set("SLATE_TEST_FAULT_REINDEX", "moved1975");
    assert_eq!(vault_tasks(&session), no_markers());
    assert_eq!(index_paths(&session, "files"), strings(&["moved1975.md"]));
    assert_eq!(
        marker_rows(&session),
        vec![
            ("moved1975.md".to_string(), 11, false, stored_epoch),
            ("moved1975.md".to_string(), 22, true, stored_epoch),
        ]
    );

    env.clear("SLATE_TEST_FAULT_REINDEX");
    assert_eq!(vault_tasks(&session), strings(&["moved1975.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["moved1975.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// A marker under a path that names nothing is settled as it always was:
/// the lookup answers nothing, the read finds nothing, the row goes, the
/// marker is cleared and the host hears the path deleted.
#[test]
fn a_marker_under_a_path_that_names_nothing_is_settled_as_before() {
    let (tmp, session) = make_vault(|provider| {
        provider.write_file("gone1975.md", b"- [ ] one\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    std::fs::remove_file(tmp.path().join("gone1975.md")).unwrap();
    plant_marker(&session, "gone1975.md", false);
    let recorder = ChangeRecorder::on(&session);

    assert_eq!(vault_tasks(&session), no_markers());
    assert_eq!(index_paths(&session, "files"), no_markers());
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
    assert_eq!(recorder.take(), strings(&["Deleted gone1975.md"]));
}

/// What the bind step costs: one stored-spelling lookup for each path the
/// sweep selected, one more for a path that turned out to be an alias (the
/// second look, inside the writer transaction), and none anywhere else. A
/// task query with no marker asks for none, a marker too fresh to be
/// selected asks for none, and a scan asks for none.
#[test]
fn the_stored_spelling_is_looked_up_for_selected_paths_only_and_twice_for_an_alias() {
    let (_tmp, provider, session) = one_alias_vault();
    let lookups = || provider.lookups.load(std::sync::atomic::Ordering::SeqCst);
    let after_open = lookups();

    session.scan_initial(&CancelToken::new()).unwrap();
    vault_tasks(&session);
    assert_eq!(lookups(), after_open, "no marker, no lookup");

    // A writer's marker, registered now: in flight, never selected.
    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "INSERT INTO text_write_intents(path, created_ms, token, registered_epoch)
             VALUES ('ALIAS.md', ?1, 7, 0)",
            rusqlite::params![now_ms()],
        )
        .unwrap();
    }
    vault_tasks(&session);
    assert_eq!(lookups(), after_open, "a fresh marker is not looked up");
    {
        let conn = session.conn.lock().unwrap();
        conn.execute("DELETE FROM text_write_intents", []).unwrap();
    }

    // Two tokens under one path are one path: one lookup.
    plant_marker(&session, "stored.md", false);
    plant_marker(&session, "stored.md", false);
    vault_tasks(&session);
    assert_eq!(lookups(), after_open + 1, "one lookup for a selected path");
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());

    plant_marker(&session, "ALIAS.md", false);
    plant_marker(&session, "stored.md", false);
    vault_tasks(&session);
    assert_eq!(
        lookups(),
        after_open + 4,
        "two for the alias, one for the stored spelling"
    );
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());

    vault_tasks(&session);
    assert_eq!(lookups(), after_open + 4, "settled markers cost nothing");
}

/// The volume's answer can move between the sweep's lookup and its writer
/// transaction: another Slate process case-renames the note the other way
/// and commits, so the spelling the sweep took for the alias is now the
/// stored one and the index row stands under it. The sweep looks again
/// inside the transaction. An answer that moved changes nothing: the row,
/// its history binding and the marker are as they were, and nothing is
/// sent. Before this, the sweep removed that row and gave the note a new
/// one under the spelling that had become the alias. The next sweep, with a
/// steady answer, settles the marker.
#[test]
fn a_marker_whose_stored_spelling_moved_under_the_sweep_is_left_for_the_next_one() {
    let (_tmp, provider, session) = one_alias_vault();
    // The other process's rename has landed in the index: the row is under
    // the spelling this sweep is about to take for an alias.
    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "UPDATE files SET path = 'ALIAS.md', name = 'ALIAS.md' WHERE path = 'stored.md'",
            [],
        )
        .unwrap();
    }
    bind_history(&session, "ALIAS.md", "kept-1975");
    plant_marker_as(&session, "ALIAS.md", 31, false, 0);
    let recorder = ChangeRecorder::on(&session);
    // Before the transaction the volume still answered the old way; inside
    // it, the rename has landed and the path is its own stored spelling.
    provider
        .alias_answers
        .lock()
        .unwrap()
        .extend(["stored.md", "ALIAS.md"]);

    assert_eq!(vault_tasks(&session), strings(&["ALIAS.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["ALIAS.md"]));
    assert_eq!(
        history_binding(&session, "ALIAS.md").as_deref(),
        Some("kept-1975")
    );
    assert_eq!(
        marker_rows(&session),
        vec![("ALIAS.md".to_string(), 31, false, 0)]
    );
    assert_eq!(recorder.take(), no_markers());

    // A steady answer: the path is its own stored spelling, so the marker
    // is settled by reading it, in place.
    provider.alias_answers.lock().unwrap().push_back("ALIAS.md");
    assert_eq!(vault_tasks(&session), strings(&["ALIAS.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["ALIAS.md"]));
    assert_eq!(
        history_binding(&session, "ALIAS.md").as_deref(),
        Some("kept-1975")
    );
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
    assert_eq!(recorder.take(), strings(&["Modified ALIAS.md"]));
}

/// The second lookup can fail too. It is the marker's repair error, as the
/// first one's is: the row the marker's own key names is contained (it
/// serves no tasks while it cannot be vouched for), the row and its history
/// binding stay, the marker stays, and the query answers.
#[test]
fn a_second_lookup_that_fails_is_the_markers_repair_error() {
    let (_tmp, provider, session) = one_alias_vault();
    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "UPDATE files SET path = 'ALIAS.md', name = 'ALIAS.md' WHERE path = 'stored.md'",
            [],
        )
        .unwrap();
    }
    bind_history(&session, "ALIAS.md", "kept-1975");
    plant_marker(&session, "ALIAS.md", false);
    provider
        .alias_answers
        .lock()
        .unwrap()
        .extend(["stored.md", LOOKUP_FAILS]);

    assert_eq!(vault_tasks(&session), no_markers());
    assert_eq!(index_paths(&session, "files"), strings(&["ALIAS.md"]));
    assert_eq!(
        history_binding(&session, "ALIAS.md").as_deref(),
        Some("kept-1975")
    );
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["ALIAS.md"])
    );
}

/// Round 22's token discipline through the bind step: the repair clears
/// the tokens the sweep selected, the moved ones among them, and no other.
/// A writer whose save is in flight on the stored spelling has a fresh
/// token there, never selected. It still stands after the sweep moved an
/// alias marker onto that key and read the note.
#[test]
fn a_live_writers_token_under_the_stored_spelling_outlives_the_bind() {
    let (_tmp, _provider, session) = one_alias_vault();
    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "INSERT INTO text_write_intents(path, created_ms, token, registered_epoch)
             VALUES ('stored.md', ?1, 41, 0)",
            rusqlite::params![now_ms()],
        )
        .unwrap();
    }
    plant_marker_as(&session, "ALIAS.md", 42, false, 0);

    assert_eq!(vault_tasks(&session), strings(&["stored.md: one"]));

    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    let left: Vec<(String, i64)> = marker_rows(&session)
        .into_iter()
        .map(|(path, token, _, _)| (path, token))
        .collect();
    assert_eq!(left, vec![("stored.md".to_string(), 41)]);
}

/// Contract 32 I7 at the sweep: when the stored spelling cannot be looked
/// up, the marker stays, nothing is read through the spelling that did not
/// resolve, no row is added, and the task query still answers. The marker
/// is settled by the first sweep that can look the spelling up.
#[test]
fn a_marker_whose_stored_spelling_cannot_be_looked_up_stays_and_adds_no_row() {
    let (_tmp, provider, session) = one_alias_vault();
    plant_marker(&session, "ALIAS.md", false);
    *provider.lookup_fails_for.lock().unwrap() = Some("ALIAS.md");

    assert_eq!(vault_tasks(&session), strings(&["stored.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["ALIAS.md"])
    );

    *provider.lookup_fails_for.lock().unwrap() = None;
    assert_eq!(vault_tasks(&session), strings(&["stored.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// The write-intent protocol's per-path deferral follows the stored
/// spelling: while an active move holds the structural lock and a held
/// marker stands under the stored spelling, a marker under an alias of it
/// waits too. Both are settled once the move is over.
#[test]
fn a_marker_under_an_alias_waits_while_a_move_owns_the_stored_spelling() {
    let (_tmp, _provider, session) = one_alias_vault();
    plant_marker(&session, "stored.md", true);
    plant_marker(&session, "ALIAS.md", false);

    let active_move = VaultStructuralLock::acquire(&session.interior).unwrap();
    assert_eq!(vault_tasks(&session), strings(&["stored.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["ALIAS.md", "stored.md"])
    );
    drop(active_move);

    assert_eq!(vault_tasks(&session), strings(&["stored.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// The other half of that rule: a held marker under the stored spelling
/// whose mover is gone (the structural lock is free) holds nothing up. One
/// note's own sweep sees only the alias marker; it claims the lock, as the
/// sweep does for a held marker under its own key, and settles the alias
/// marker in that same sweep. The held marker is the vault-wide sweep's.
#[test]
fn a_notes_own_sweep_claims_the_lock_to_settle_a_marker_under_its_alias() {
    let (_tmp, _provider, session) = one_alias_vault();
    plant_marker(&session, "stored.md", true);
    plant_marker(&session, "ALIAS.md", false);

    session.tasks_for_file("ALIAS.md").unwrap();

    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["stored.md"])
    );
    assert_eq!(
        marker_rows(&session)
            .iter()
            .map(|(_, _, held, _)| *held)
            .collect::<Vec<_>>(),
        vec![true],
        "the held marker under the stored spelling is left for its own sweep"
    );

    assert_eq!(vault_tasks(&session), strings(&["stored.md: one"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// A database an earlier build damaged: the second row is already there
/// and a marker under its spelling is swept again (a second rename, or an
/// undo). The row under the alias goes and the task is listed once. The
/// stored row is the one that was there, read again.
///
/// A host hears one thing and no more: the stored note was read again
/// (`Modified`, as after a repair of a row that stood). Nothing is sent
/// for the alias path. `Deleted` would tell a reader that a file on disk is
/// gone, and `Renamed` onto a spelling a host already holds (both rows were
/// listed) would put two open buffers on one path.
#[test]
fn a_row_an_earlier_build_left_under_an_alias_goes_when_its_marker_is_swept() {
    let (_tmp, _provider, session) = one_alias_vault();
    plant_alias_row(&session, "stored.md", "ALIAS.md");
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["ALIAS.md", "stored.md"]),
        "premise: the damaged database holds both rows"
    );
    bind_history(&session, "stored.md", "kept-1975");
    plant_marker(&session, "ALIAS.md", false);
    let recorder = ChangeRecorder::on(&session);

    assert_eq!(vault_tasks(&session), strings(&["stored.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
    assert_eq!(
        history_binding(&session, "stored.md").as_deref(),
        Some("kept-1975")
    );
    assert_eq!(recorder.take(), strings(&["Modified stored.md"]));
}

/// The other way a row comes to stand under an alias: a mover stopped after
/// the volume applied its case-only rename, so the only row is under the
/// old spelling and nothing is under the stored one. The sweep removes that
/// row, reads the stored spelling and gives it its row. A host hears one
/// thing: the stored note's `Created`, because the row the sweep wrote is
/// the stored spelling's first (#1704: a repair announces a first row as a
/// save of a new path does, so a host re-seats a tab missing at it).
#[test]
fn a_row_a_stopped_move_left_under_an_alias_goes_and_the_stored_spelling_gets_its_row() {
    let (_tmp, _provider, session) = one_alias_vault();
    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "UPDATE files SET path = 'ALIAS.md', name = 'ALIAS.md' WHERE path = 'stored.md'",
            [],
        )
        .unwrap();
    }
    plant_marker(&session, "ALIAS.md", true);
    plant_marker(&session, "stored.md", true);
    let recorder = ChangeRecorder::on(&session);

    assert_eq!(vault_tasks(&session), strings(&["stored.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
    assert_eq!(recorder.take(), strings(&["Created stored.md"]));
}

/// What a host's change feed holds after the sweep removed a row under an
/// alias. The removal is not announced by an event, so it is not one of the
/// session's own announced writes: the next window carries it as one file
/// removed, exactly as it carries a scan's removal of that row. The feed
/// must not claim an announcement that was never made, or no host would
/// ever hear that the row went. The read of the stored note is announced
/// (`Modified`), so it is not in the window.
#[test]
fn a_row_removed_from_under_an_alias_is_in_the_hosts_next_change_feed_window() {
    let (_tmp, _provider, session) = one_alias_vault();
    plant_alias_row(&session, "stored.md", "ALIAS.md");
    plant_marker(&session, "ALIAS.md", false);
    session.register_change_feed().unwrap();

    vault_tasks(&session);

    let window = session
        .change_feed_window(None, &CancelToken::new())
        .unwrap();
    let page = session
        .change_feed_page(&window.token, None, 100, &CancelToken::new())
        .unwrap();
    let records: Vec<String> = page
        .records
        .iter()
        .map(|record| format!("{:?} {}", record.effect, record.path))
        .collect();
    assert_eq!(records, strings(&["Removed ALIAS.md"]));
    assert_eq!((window.changed, window.removed), (0, 1));
}
/// A marker under an alias with no row under it, which is every case-only
/// rename that ran to its end: nothing is sent for the alias. A host hears
/// the stored note read again, once.
#[test]
fn a_marker_under_an_alias_with_no_row_sends_nothing_for_the_alias() {
    let (_tmp, _provider, session) = one_alias_vault();
    plant_marker(&session, "ALIAS.md", false);
    plant_marker(&session, "stored.md", false);
    let recorder = ChangeRecorder::on(&session);

    vault_tasks(&session);

    assert_eq!(recorder.take(), strings(&["Modified stored.md"]));
}

/// The same database with no marker left: the next full scan removes the
/// row under the alias, and its task rows and its search row go with it.
/// This held before #1975 was fixed; it is pinned here because it is the
/// only repair a database gets once the markers are gone.
#[test]
fn a_scan_removes_a_row_an_earlier_build_left_under_an_alias() {
    let (_tmp, session) = make_vault(|provider| {
        provider
            .write_file("stored.md", b"- [ ] one zebrafish\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    plant_alias_row(&session, "stored.md", "STORED.md");
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["STORED.md", "stored.md"]),
        "premise: the damaged database holds both rows"
    );
    assert_eq!(fts_match_count(&session, "zebrafish"), 2);

    session.scan_initial(&CancelToken::new()).unwrap();

    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(
        vault_tasks(&session),
        strings(&["stored.md: one zebrafish"])
    );
    assert_eq!(fts_match_count(&session, "zebrafish"), 1);
}

/// A vault whose root keeps `A.md` and `a.md` as two files, scanned, or
/// `None` where the volume cannot: a Linux volume as it is, and on Windows a
/// folder switched to case-sensitive names, which needs the Windows
/// Subsystem for Linux feature and no elevation.
fn two_files_by_case_vault() -> Option<(tempfile::TempDir, VaultSession)> {
    let tmp = tempfile::tempdir().unwrap();
    #[cfg(windows)]
    {
        let switched = std::process::Command::new("fsutil")
            .args(["file", "setCaseSensitiveInfo"])
            .arg(tmp.path())
            .arg("enable")
            .output()
            .is_ok_and(|output| output.status.success());
        if !switched {
            // This machine cannot make a case-sensitive folder.
            return None;
        }
    }
    std::fs::write(tmp.path().join("A.md"), b"- [ ] upper\n").unwrap();
    std::fs::write(tmp.path().join("a.md"), b"- [ ] lower\n").unwrap();
    let names = std::fs::read_dir(tmp.path()).unwrap().count();
    if names != 2 {
        // This volume keeps one file for `A.md` and `a.md`.
        return None;
    }
    let session = VaultSession::from_filesystem(tmp.path().to_path_buf()).unwrap();
    session.scan_initial(&CancelToken::new()).unwrap();
    Some((tmp, session))
}

/// Two real files whose names differ only by case are two files: a marker
/// under each is settled by reading each, and both rows stay, each the row
/// it was. The volume says which spellings are aliases; no case rule does
/// (contract 32 I1).
///
/// Where the volume cannot hold both names the fact has nothing to run on.
/// It says which happened, so a run's output shows whether it ran.
// The line printed is the fact's own record and names no vault path; #507's
// no-stdout rule is for slate-core itself.
#[allow(clippy::disallowed_macros)]
#[test]
fn two_files_whose_names_differ_only_by_case_keep_two_rows() {
    let Some((_tmp, session)) = two_files_by_case_vault() else {
        println!(
            "two_files_whose_names_differ_only_by_case_keep_two_rows: SKIPPED, this volume cannot hold both names"
        );
        return;
    };
    println!(
        "two_files_whose_names_differ_only_by_case_keep_two_rows: RAN on a folder that holds both names"
    );
    assert_eq!(index_paths(&session, "files"), strings(&["A.md", "a.md"]));
    bind_history(&session, "A.md", "upper-1975");
    bind_history(&session, "a.md", "lower-1975");
    plant_marker(&session, "A.md", false);
    plant_marker(&session, "a.md", false);
    let recorder = ChangeRecorder::on(&session);

    let mut tasks = vault_tasks(&session);
    tasks.sort();
    assert_eq!(tasks, strings(&["A.md: upper", "a.md: lower"]));
    assert_eq!(index_paths(&session, "files"), strings(&["A.md", "a.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
    assert_eq!(
        (
            history_binding(&session, "A.md"),
            history_binding(&session, "a.md"),
        ),
        (
            Some("upper-1975".to_string()),
            Some("lower-1975".to_string()),
        )
    );
    assert_eq!(
        recorder.take(),
        strings(&["Modified A.md", "Modified a.md"])
    );
}

/// The two repair routes a host calls with a path of its own bind it as a
/// save does (contract 32 I2 and I3): through an alias they read the stored
/// row again and add none. On every platform, through the stand-in
/// provider, and on a real volume where it aliases. It says whether the
/// real-volume half ran, so a run's output shows it.
// The line printed is the fact's own record and names no vault path; #507's
// no-stdout rule is for slate-core itself.
#[allow(clippy::disallowed_macros)]
#[test]
fn a_hosts_repair_through_an_alias_reads_the_stored_row_and_adds_none() {
    let (tmp, _provider, session) = one_alias_vault();
    std::fs::write(tmp.path().join("stored.md"), b"- [ ] one\n- [ ] two\n").unwrap();
    session.reindex_path("ALIAS.md").unwrap();
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(
        vault_tasks(&session),
        strings(&["stored.md: one", "stored.md: two"])
    );

    std::fs::write(tmp.path().join("stored.md"), b"- [ ] three\n").unwrap();
    let outcome = session.repair_or_contain_path("ALIAS.md").unwrap();
    assert_eq!(outcome, TaskIndexRepairOutcome::Repaired);
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(vault_tasks(&session), strings(&["stored.md: three"]));

    let Some((_tmp, session)) = aliasing_vault() else {
        println!(
            "a_hosts_repair_through_an_alias_reads_the_stored_row_and_adds_none: SKIPPED on a real volume, this one keeps case; the stand-in half ran"
        );
        return;
    };
    println!(
        "a_hosts_repair_through_an_alias_reads_the_stored_row_and_adds_none: RAN on a real volume that aliases, after the stand-in half"
    );
    session.reindex_path("notes/alpha.md").unwrap();
    assert_eq!(index_paths(&session, "files"), strings(&["Notes/Alpha.md"]));
    let outcome = session.repair_or_contain_path("notes/alpha.md").unwrap();
    assert_eq!(outcome, TaskIndexRepairOutcome::Repaired);
    assert_eq!(index_paths(&session, "files"), strings(&["Notes/Alpha.md"]));
}

/// Contract 32 I7 at the host's repair routes: a lookup that fails reads
/// nothing through the spelling that did not resolve and adds no row.
/// `reindex_path` hands the failure back. `repair_or_contain_path` answers
/// `Contained`, as for any file it cannot read, and leaves an aged marker
/// under the spelling the host gave, which the next sweep that can look the
/// spelling up settles under the stored one.
#[test]
fn a_hosts_repair_whose_lookup_fails_reads_nothing_and_adds_no_row() {
    let (_tmp, provider, session) = one_alias_vault();
    *provider.lookup_fails_for.lock().unwrap() = Some("ALIAS.md");

    assert!(matches!(
        session.reindex_path("ALIAS.md"),
        Err(VaultError::Io(_))
    ));
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));

    let outcome = session.repair_or_contain_path("ALIAS.md").unwrap();
    assert_eq!(outcome, TaskIndexRepairOutcome::Contained);
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["ALIAS.md"])
    );

    *provider.lookup_fails_for.lock().unwrap() = None;
    assert_eq!(vault_tasks(&session), strings(&["stored.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["stored.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// Found on the way (#1975's design, item b): a folder's case-only rename
/// moves the rows of the folders inside it too. Before the fix the index
/// update asked the volume whether `Docs/Sub` was still there, the alias
/// answered yes, and the row stayed under the old spelling, so the Files
/// tree showed no folder inside `docs` until the next scan.
#[test]
fn a_folders_case_only_rename_moves_the_rows_of_the_folders_inside_it() {
    let (_tmp, session) = make_vault(|provider| {
        provider
            .write_file("Docs/Sub/Inner.md", b"# inner\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    session.rename_folder("Docs", "docs").unwrap();

    assert_eq!(
        index_paths(&session, "dirs"),
        strings(&["docs", "docs/Sub"])
    );
    let listing = session
        .list_dir_children("docs", Paging::first(10))
        .unwrap();
    let folders: Vec<String> = listing.dirs.into_iter().map(|dir| dir.path).collect();
    assert_eq!(folders, strings(&["docs/Sub"]));
}

/// What the rule that D4 narrowed is for (write-intent protocol, the
/// final-confirmation review: "Directory rows apply the same source-Live
/// rule so file and directory trees cannot split"): a folder inside the
/// moved one that is there again under its own old path when the index is
/// updated, because a save recreated it after the rename, keeps its row.
/// Moving that row would leave the files saved there with no folder row.
#[test]
fn a_folder_recreated_at_its_old_path_keeps_its_row_through_a_folder_move() {
    let (tmp, session) = make_vault(|provider| {
        provider.write_file("f1975/sub/a.md", b"# a\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    assert_eq!(
        index_paths(&session, "dirs"),
        strings(&["f1975", "f1975/sub"])
    );

    // The folder moved on disk, and a save then recreated the inner folder
    // at its old path.
    std::fs::rename(tmp.path().join("f1975"), tmp.path().join("g1975")).unwrap();
    std::fs::create_dir_all(tmp.path().join("f1975").join("sub")).unwrap();
    {
        let mut conn = session.conn.lock().unwrap();
        let tx = conn.transaction().unwrap();
        rename_prefix_in_index(
            &tx,
            session.provider.as_ref(),
            "f1975",
            "g1975",
            &[("f1975/sub/a.md".to_string(), "g1975/sub/a.md".to_string())],
        )
        .unwrap();
        tx.commit().unwrap();
    }

    assert_eq!(
        index_paths(&session, "dirs"),
        strings(&["f1975/sub", "g1975"])
    );
}

/// A scanned vault holding `files` (each a path and its bytes, with its
/// folders), on a provider that also reaches `stored` as `alias`.
fn one_alias_vault_holding(
    stored: &'static str,
    alias: &'static str,
    files: &[(&str, &[u8])],
) -> (tempfile::TempDir, Arc<OneAliasProvider>, VaultSession) {
    let tmp = tempfile::tempdir().unwrap();
    for &(path, bytes) in files {
        let on_disk = tmp.path().join(path);
        std::fs::create_dir_all(on_disk.parent().unwrap()).unwrap();
        std::fs::write(&on_disk, bytes).unwrap();
    }
    let provider = Arc::new(OneAliasProvider {
        inner: FsVaultProvider::new(tmp.path().to_path_buf()),
        alias,
        stored,
        lookup_fails_for: std::sync::Mutex::new(None),
        alias_answers: std::sync::Mutex::new(std::collections::VecDeque::new()),
        lookups: std::sync::atomic::AtomicUsize::new(0),
        looked_up: std::sync::Mutex::new(Vec::new()),
        kind_unread_for: std::sync::Mutex::new(None),
    });
    let session = VaultSession::open(
        Arc::clone(&provider) as Arc<dyn VaultProvider>,
        SessionConfig::new(tmp.path().join(".slate")),
    )
    .unwrap();
    session.scan_initial(&CancelToken::new()).unwrap();
    (tmp, provider, session)
}

/// A `.base` with one view.
const BASE_1955: &[u8] = b"views:\n  - type: table\n    name: View\n";

/// #1955 (comment 6934246381, item 1): a `.base` opened through an alias of
/// its stored spelling adds no `files` row. Before, the open's index check
/// and its read used the spelling the caller gave, so a base the index held
/// under its stored spelling got a second row under the alias.
#[test]
fn a_base_opened_through_an_alias_adds_no_row() {
    let (_tmp, _provider, session) = one_alias_vault_holding(
        "view1955.base",
        "VIEW1955.base",
        &[("view1955.base", BASE_1955)],
    );
    assert_eq!(index_paths(&session, "files"), strings(&["view1955.base"]));

    session.open_base("VIEW1955.base").unwrap();

    assert_eq!(index_paths(&session, "files"), strings(&["view1955.base"]));
}

/// A `.base` whose formulas read `this.file.name` and `this.file.path`.
const BASE_THIS_1955: &str = r#"formulas:
  selfName: "this.file.name"
  selfPath: "this.file.path"
views:
  - type: table
    name: View
    order:
      - file.name
      - formula.selfName
      - formula.selfPath
"#;

/// #1955, comment 6934246381, item 1, as contract 32 I3 rules it: a
/// `.base` opened through an alias spelling names the stored spelling as
/// `this`, so `this.file.name` and `this.file.path` read the one row the
/// index holds and never the spelling the caller typed.
#[test]
fn a_base_opened_through_an_alias_names_the_stored_spelling_as_this() {
    let (_tmp, _provider, session) = one_alias_vault_holding(
        "this1955.base",
        "THIS1955.base",
        &[("this1955.base", BASE_THIS_1955.as_bytes())],
    );

    let handle = session.open_base("THIS1955.base").unwrap();
    let result = session
        .base_execute(handle, 0, None, None, &CancelToken::new())
        .unwrap();

    assert_eq!(result.view_error, None);
    assert_eq!(result.rows.len(), 1);
    assert_eq!(result.rows[0].values[1].display, "this1955.base");
    assert_eq!(result.rows[0].values[2].display, "this1955.base");
}

/// The targets of `source`'s links, in document order.
fn link_targets(session: &VaultSession, source: &str) -> Vec<Option<String>> {
    session
        .outgoing_links(source)
        .unwrap()
        .into_iter()
        .map(|link| link.target_path)
        .collect()
}

/// Resolve the one link whose authored target is `target_raw` to
/// `target_path`, as the index resolved it while a row stood there.
fn point_link_at(session: &VaultSession, target_raw: &str, target_path: &str) {
    let conn = session.conn.lock().unwrap();
    let changed = conn
        .execute(
            "UPDATE links SET target_path = ?1 WHERE target_raw = ?2",
            rusqlite::params![target_path, target_raw],
        )
        .unwrap();
    assert_eq!(changed, 1, "premise: one link names {target_raw}");
}

/// #1955 (comment 6934246381, item 2), the scan's half: a link another note
/// resolved to a row under an alias resolves to the stored note once a scan
/// removes that row. Before, the scan removed the row and left the link on
/// the alias spelling, where no row stands, and later scans did not change
/// it, so Backlinks and the graph read it as dangling.
#[test]
fn a_link_resolved_to_a_removed_alias_row_resolves_to_the_stored_note_after_a_scan() {
    let (_tmp, _provider, session) = one_alias_vault_holding(
        "linked1955.md",
        "LINKED1955.md",
        &[
            ("linked1955.md", "- [ ] one\n".as_bytes()),
            ("New.md", "[[LINKED1955]]\n".as_bytes()),
        ],
    );
    plant_alias_row(&session, "linked1955.md", "LINKED1955.md");
    point_link_at(&session, "LINKED1955", "LINKED1955.md");

    session.scan_initial(&CancelToken::new()).unwrap();

    assert_eq!(
        index_paths(&session, "files"),
        strings(&["New.md", "linked1955.md"])
    );
    assert_eq!(
        link_targets(&session, "New.md"),
        vec![Some("linked1955.md".to_string())]
    );
}

/// Item 2, the sweep's half: the bind step removes the row under the alias,
/// and the link that named it resolves to the stored note in the same sweep.
#[test]
fn a_link_resolved_to_an_alias_row_the_sweep_removes_resolves_to_the_stored_note() {
    let (_tmp, _provider, session) = one_alias_vault_holding(
        "swept1955.md",
        "SWEPT1955.md",
        &[
            ("swept1955.md", "- [ ] one\n".as_bytes()),
            ("New.md", "[[SWEPT1955]]\n".as_bytes()),
        ],
    );
    plant_alias_row(&session, "swept1955.md", "SWEPT1955.md");
    point_link_at(&session, "SWEPT1955", "SWEPT1955.md");
    plant_marker(&session, "SWEPT1955.md", false);

    assert_eq!(vault_tasks(&session), strings(&["swept1955.md: one"]));
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["New.md", "swept1955.md"])
    );
    assert_eq!(
        link_targets(&session, "New.md"),
        vec![Some("swept1955.md".to_string())]
    );
}

/// #1955 (comment 6934246381, item 3): a move that starts after the sweep
/// selected its markers keeps its source row. The mover takes the
/// structural lock, plants a held marker under each spelling and renames
/// the file, all between the sweep's selection and its repair. The repair
/// sees the held marker under its own writer lock and leaves the path to
/// the sweep after the move. Before, the repair found the source gone and
/// removed its row, so the mover's index commit failed on the missing
/// source and rolled the rename back.
#[test]
fn a_move_that_starts_after_the_sweeps_selection_keeps_its_source_row() {
    let (tmp, session) = make_vault(|provider| {
        provider.write_file("mover1955.md", b"- [ ] one\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    // A save's marker, aged: the sweep selects it.
    plant_marker(&session, "mover1955.md", false);
    let db_path = session.conn.lock().unwrap().path().unwrap().to_string();
    let root = tmp.path().to_path_buf();
    // A move holds the structural lock from before it plants its markers
    // until its index commit.
    let active_move = VaultStructuralLock::acquire(&session.interior).unwrap();
    crate::session::orphan_repair_seam::install(move || {
        let conn = crate::db::open_connection(
            std::path::Path::new(&db_path),
            crate::db::Access::ReadWrite,
        )
        .unwrap();
        for path in ["mover1955.md", "moved1955.md"] {
            conn.execute(
                "INSERT INTO text_write_intents(path, created_ms, token, registered_epoch)
                 VALUES (?1, ?2, ?3, 0)",
                rusqlite::params![
                    path,
                    VaultSession::HELD_MOVE_MARKER_MS,
                    fresh_intent_token()
                ],
            )
            .unwrap();
        }
        std::fs::rename(root.join("mover1955.md"), root.join("moved1955.md")).unwrap();
    });

    vault_tasks(&session);

    assert_eq!(index_paths(&session, "files"), strings(&["mover1955.md"]));
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["moved1955.md", "mover1955.md", "mover1955.md"])
    );

    // The move stopped after its rename. Once its lock is free, the next
    // sweep settles both spellings.
    drop(active_move);
    assert_eq!(vault_tasks(&session), strings(&["moved1955.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["moved1955.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// #1955 (comment 6934246381, item 5): a mover that stopped after the volume
/// applied its case-only rename of a folder, and before its index commit,
/// leaves the folder's row and the note's row under the old spelling and a
/// held marker under each spelling of the note. After the next task query
/// the folder is listed once, under the spelling the volume holds. Before,
/// the sweep moved the note's row and left the folder's row under the old
/// spelling, so the Files tree showed the old folder, empty, and no new
/// one until a scan.
#[test]
fn a_stopped_case_only_folder_rename_leaves_the_folder_listed_under_the_stored_spelling() {
    let (_tmp, _provider, session) = one_alias_vault_holding(
        "docs1955/Note.md",
        "Docs1955/Note.md",
        &[("docs1955/Note.md", "- [ ] one\n".as_bytes())],
    );
    // The index as the mover left it: every row under the old spelling.
    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "UPDATE files SET path = 'Docs1955/Note.md' WHERE path = 'docs1955/Note.md'",
            [],
        )
        .unwrap();
        conn.execute(
            "UPDATE dirs SET path = 'Docs1955', name = 'Docs1955' WHERE path = 'docs1955'",
            [],
        )
        .unwrap();
    }
    assert_eq!(index_paths(&session, "dirs"), strings(&["Docs1955"]));
    plant_marker(&session, "Docs1955/Note.md", true);
    plant_marker(&session, "docs1955/Note.md", true);

    assert_eq!(vault_tasks(&session), strings(&["docs1955/Note.md: one"]));
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["docs1955/Note.md"])
    );
    assert_eq!(index_paths(&session, "dirs"), strings(&["docs1955"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// #1955 (comment 6934246381, item 6): a folder's case-only rename moves a
/// stray row with the folder. A stray is a row under the folder that the
/// rename's frozen list did not hold. Its old path still answers on an
/// aliasing volume, as an alias of the new one, so the index update asks
/// the volume for the stored spelling, as it does for the folders inside.
/// Before, it asked only whether the old path answered, kept the row under
/// the alias and left both spellings to a sweep.
#[test]
fn a_stray_row_under_a_case_renamed_folder_moves_with_it() {
    let (_tmp, _provider, session) = one_alias_vault_holding(
        "pile1955/Stray.md",
        "Pile1955/Stray.md",
        &[
            ("pile1955/Note.md", "# note\n".as_bytes()),
            ("pile1955/Stray.md", "# stray\n".as_bytes()),
        ],
    );
    // The index as it stood before the rename, which the volume applied.
    {
        let conn = session.conn.lock().unwrap();
        for (from, to) in [
            ("pile1955/Note.md", "Pile1955/Note.md"),
            ("pile1955/Stray.md", "Pile1955/Stray.md"),
        ] {
            conn.execute(
                "UPDATE files SET path = ?1 WHERE path = ?2",
                rusqlite::params![to, from],
            )
            .unwrap();
        }
        conn.execute(
            "UPDATE dirs SET path = 'Pile1955', name = 'Pile1955' WHERE path = 'pile1955'",
            [],
        )
        .unwrap();
    }
    {
        let mut conn = session.conn.lock().unwrap();
        let tx = conn.transaction().unwrap();
        rename_prefix_in_index(
            &tx,
            session.provider.as_ref(),
            "Pile1955",
            "pile1955",
            &[(
                "Pile1955/Note.md".to_string(),
                "pile1955/Note.md".to_string(),
            )],
        )
        .unwrap();
        tx.commit().unwrap();
    }

    assert_eq!(
        index_paths(&session, "files"),
        strings(&["pile1955/Note.md", "pile1955/Stray.md"])
    );
    assert_eq!(index_paths(&session, "dirs"), strings(&["pile1955"]));
}

/// #1955 (comment 6934246381, item 6, as narrowed in review): a
/// stray's old path counts as absent only when the volume answers it with
/// the path this move gives the row. Under an in-vault junction ancestor
/// the old path answers with the junction target's spelling, which names
/// another entry that is there, so the stray's row stays live and both
/// paths are marked for the sweep to read. The folder rows keep their
/// rule: a folder reached only through a junction is one no scan indexes
/// (a scan skips links), so its row follows the move, as a scan's would.
///
/// No walk puts a row under a junction: a scan skips links, and a save,
/// a create or a move refuses a junction among its folders (#1451). The
/// volume below is what a writer racing the move could leave, so the fact
/// calls the index step directly.
#[cfg(windows)]
#[test]
fn a_stray_row_under_an_in_vault_junction_ancestor_stays_live() {
    let (tmp, session) = make_vault(|provider| {
        provider
            .write_file("src1955/Stray.md", b"# stray\n")
            .unwrap();
        provider
            .write_file("src1955/sub1955/Note.md", b"# note\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    // The move took `src1955` to `dst1955` with the stray in it; then a
    // junction at `src1955` leads to `inside1955`, which holds a
    // `Stray.md` and a `sub1955` of its own.
    let root = tmp.path();
    std::fs::rename(root.join("src1955"), root.join("dst1955")).unwrap();
    std::fs::create_dir_all(root.join("inside1955").join("sub1955")).unwrap();
    std::fs::write(root.join("inside1955").join("Stray.md"), "# inside\n").unwrap();
    std::fs::create_dir(root.join("src1955")).unwrap();
    crate::vault::test_support::junction(&root.join("src1955"), &root.join("inside1955"));
    let stored = |path: &str| session.canonical_path(path).unwrap();
    assert_eq!(
        stored("src1955/Stray.md").as_deref(),
        Some("inside1955/Stray.md")
    );
    assert_eq!(
        stored("src1955/sub1955").as_deref(),
        Some("inside1955/sub1955")
    );

    {
        let mut conn = session.conn.lock().unwrap();
        let tx = conn.transaction().unwrap();
        rename_prefix_in_index(
            &tx,
            session.provider.as_ref(),
            "src1955",
            "dst1955",
            &[(
                "src1955/sub1955/Note.md".to_string(),
                "dst1955/sub1955/Note.md".to_string(),
            )],
        )
        .unwrap();
        tx.commit().unwrap();
    }

    assert_eq!(
        index_paths(&session, "files"),
        strings(&["dst1955/sub1955/Note.md", "src1955/Stray.md"])
    );
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["dst1955/Stray.md", "src1955/Stray.md"])
    );
    assert_eq!(
        index_paths(&session, "dirs"),
        strings(&["dst1955", "dst1955/sub1955"])
    );
}

/// 46-03 red team round 1, finding 1: a scan's prune that sets dangling a
/// link to a row under an alias names the link's source for the graph only
/// while that source's row stands. Here the source sorts after the alias
/// row and was deleted too, so the same prune removes it. Before, the
/// scan's tail replayed a linkset change for the removed source: a debug
/// build stopped on the replay's assertion, and a release build dropped
/// the graph.
#[test]
fn a_scan_that_prunes_the_source_of_a_link_to_an_alias_row_keeps_the_graph_live() {
    let (tmp, _provider, session) = one_alias_vault_holding(
        "a1955.md",
        "A1955.md",
        &[
            ("a1955.md", "# a\n".as_bytes()),
            ("gone1955.md", "[[A1955]]\n".as_bytes()),
        ],
    );
    plant_alias_row(&session, "a1955.md", "A1955.md");
    point_link_at(&session, "A1955", "A1955.md");
    std::fs::remove_file(tmp.path().join("gone1955.md")).unwrap();
    let _ = session.with_graph(|g| g.node_count()).unwrap(); // the graph is live

    session.scan_initial(&CancelToken::new()).unwrap();

    assert_eq!(index_paths(&session, "files"), strings(&["a1955.md"]));
    assert!(session.graph_is_built(), "the scan dropped the graph");
    let fresh = session.graph_rebuild_reference().unwrap();
    assert!(
        session.with_graph(|g| g.deep_equals(&fresh)).unwrap(),
        "the graph after the scan differs from a rebuild"
    );
}

/// 46-03 red team round 1, finding 4: a folder's case-only rename whose
/// stray row (under the old spelling) has a row standing at its new path
/// already, as a save through the alias writes one, keeps both rows and
/// marks both paths, and the sweep removes the row under the alias. Before,
/// the stray's update hit the table's unique path and the rename's index
/// step failed.
#[test]
fn a_stray_row_whose_new_path_has_a_row_already_is_left_to_the_sweep() {
    let (_tmp, _provider, session) = one_alias_vault_holding(
        "heap1955/Stray.md",
        "Heap1955/Stray.md",
        &[
            ("heap1955/Note.md", "# note\n".as_bytes()),
            ("heap1955/Stray.md", "# stray\n".as_bytes()),
        ],
    );
    // The index as it stood before the rename, plus the save's row.
    plant_alias_row(&session, "heap1955/Stray.md", "Heap1955/Stray.md");
    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "UPDATE files SET path = 'Heap1955/Note.md' WHERE path = 'heap1955/Note.md'",
            [],
        )
        .unwrap();
        conn.execute(
            "UPDATE dirs SET path = 'Heap1955', name = 'Heap1955' WHERE path = 'heap1955'",
            [],
        )
        .unwrap();
    }
    {
        let mut conn = session.conn.lock().unwrap();
        let tx = conn.transaction().unwrap();
        rename_prefix_in_index(
            &tx,
            session.provider.as_ref(),
            "Heap1955",
            "heap1955",
            &[(
                "Heap1955/Note.md".to_string(),
                "heap1955/Note.md".to_string(),
            )],
        )
        .unwrap();
        tx.commit().unwrap();
    }
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["Heap1955/Stray.md", "heap1955/Note.md", "heap1955/Stray.md",])
    );
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["Heap1955/Stray.md", "heap1955/Stray.md"])
    );

    let _ = vault_tasks(&session);

    assert_eq!(
        index_paths(&session, "files"),
        strings(&["heap1955/Note.md", "heap1955/Stray.md"])
    );
    assert_eq!(index_paths(&session, "dirs"), strings(&["heap1955"]));
}

/// 46-03 red team round 1, finding 2: the sweep's bind step never moves a
/// junction's rows onto its target. A path under an in-vault junction binds
/// to the target's spelling; the junction itself is a link, which no scan
/// lists, so its rows stay while a note stands under them (here the old
/// `proj1955/sub1955/Note.md`) and would otherwise go (Codex round 5).
/// Before, the bind step took every same-depth folder that differed for an
/// alias, and moved `proj1955`'s rows onto `arch1955`.
#[cfg(windows)]
#[test]
fn a_bind_through_an_in_vault_junction_moves_no_folder_rows() {
    let (tmp, session) = make_vault(|provider| {
        provider
            .write_file("proj1955/sub1955/Note.md", b"# note\n")
            .unwrap();
        provider
            .write_file("arch1955/Stray.md", b"# stray\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    // `proj1955` went elsewhere outside Slate, and a junction to
    // `arch1955` took its name.
    let root = tmp.path();
    std::fs::rename(root.join("proj1955"), root.join("gone1955")).unwrap();
    std::fs::create_dir(root.join("proj1955")).unwrap();
    crate::vault::test_support::junction(&root.join("proj1955"), &root.join("arch1955"));
    let stored = |path: &str| session.canonical_path(path).unwrap();
    assert_eq!(
        stored("proj1955/Stray.md").as_deref(),
        Some("arch1955/Stray.md")
    );
    let dirs = strings(&["arch1955", "proj1955", "proj1955/sub1955"]);
    assert_eq!(index_paths(&session, "dirs"), dirs);
    plant_marker(&session, "proj1955/Stray.md", false);

    let _ = vault_tasks(&session);

    assert_eq!(index_paths(&session, "dirs"), dirs);
}

/// The paths of the graph's file nodes, in the graph's canonical order.
fn graph_file_nodes(session: &VaultSession) -> Vec<String> {
    session
        .with_graph(|g| g.canonical_nodes())
        .unwrap()
        .into_iter()
        .filter_map(|(key, _, _)| match key {
            crate::graph::NodeKey::Path(path) => Some(path),
            _ => None,
        })
        .collect()
}

/// A canvas the stand-in aliasing provider stores as `board1955.canvas`.
const CANVAS_1955: &str = include_str!("../../../tests/fixtures/canvas/sample.canvas");

/// 46-03 red team round 2, finding 1 (item 1's class): a canvas opened
/// through an alias of its stored spelling adds no `files` row and no
/// graph node, and the handle's save and close work under the stored
/// spelling. Before, the open checked and wrote the row under the
/// caller's spelling, so the index and the graph held the canvas twice
/// until a scan.
#[test]
fn a_canvas_opened_through_an_alias_adds_no_row_and_no_graph_node() {
    let (_tmp, _provider, session) = one_alias_vault_holding(
        "board1955.canvas",
        "BOARD1955.canvas",
        &[("board1955.canvas", CANVAS_1955.as_bytes())],
    );
    let _ = session.with_graph(|g| g.node_count()).unwrap(); // the graph is live
    assert_eq!(graph_file_nodes(&session), strings(&["board1955.canvas"]));

    let info = session.open_canvas("BOARD1955.canvas").unwrap();

    assert_eq!(
        index_paths(&session, "files"),
        strings(&["board1955.canvas"])
    );
    assert_eq!(graph_file_nodes(&session), strings(&["board1955.canvas"]));

    let applied = session
        .canvas_apply(
            info.handle,
            crate::canvas::apply::CanvasAction {
                name: "create card".into(),
                ops: vec![crate::canvas::apply::CanvasOp::CreateNode {
                    id: "alias-1955".into(),
                    content: crate::canvas::apply::CanvasNodeContent::Text {
                        text: "Through the alias".into(),
                    },
                    x: 0.0,
                    y: 900.0,
                    width: 260.0,
                    height: 140.0,
                    color: None,
                }],
            },
        )
        .unwrap();
    assert!(applied.indexed, "the save's index step committed");
    session.close_canvas(info.handle);

    assert!(
        session
            .read_text("board1955.canvas")
            .unwrap()
            .contains("Through the alias")
    );
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["board1955.canvas"])
    );
    assert_eq!(graph_file_nodes(&session), strings(&["board1955.canvas"]));
    assert!(session.graph_is_built(), "the graph was dropped");
    let fresh = session.graph_rebuild_reference().unwrap();
    assert!(
        session.with_graph(|g| g.deep_equals(&fresh)).unwrap(),
        "the graph differs from a rebuild"
    );
}

/// 46-03 red team round 2, finding 2 (item 3's gap on the host's route):
/// a move that plants its held markers after the host repair's held-marker
/// check, and before its repair, keeps its source row and its held markers,
/// and the host hears `Declined`. Once the move's lock is free, the host's
/// retry repairs the old path and the next sweep settles both spellings.
/// The repair reads the deferral again under its own writer lock, as the
/// sweep's does. Before, the repair found the source gone, removed its row
/// and reported `Repaired`, and the move's index commit then failed on the
/// missing source. The mover here is in this process, so its claim is the
/// in-process one. That a mover in another process meets the same check
/// through the structural lock's sidecar file is read from the code.
#[test]
fn a_move_that_starts_after_the_host_repairs_marker_check_keeps_its_source_row() {
    let (tmp, session) = make_vault(|provider| {
        provider.write_file("host1955.md", b"- [ ] one\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let db_path = session.conn.lock().unwrap().path().unwrap().to_string();
    let root = tmp.path().to_path_buf();
    let active_move = VaultStructuralLock::acquire(&session.interior).unwrap();
    crate::session::orphan_repair_seam::install(move || {
        let conn = crate::db::open_connection(
            std::path::Path::new(&db_path),
            crate::db::Access::ReadWrite,
        )
        .unwrap();
        for path in ["host1955.md", "hosted1955.md"] {
            conn.execute(
                "INSERT INTO text_write_intents(path, created_ms, token, registered_epoch)
                 VALUES (?1, ?2, ?3, 0)",
                rusqlite::params![
                    path,
                    VaultSession::HELD_MOVE_MARKER_MS,
                    fresh_intent_token()
                ],
            )
            .unwrap();
        }
        std::fs::rename(root.join("host1955.md"), root.join("hosted1955.md")).unwrap();
    });

    let outcome = session.repair_or_contain_path("host1955.md").unwrap();

    assert_eq!(outcome, TaskIndexRepairOutcome::Declined);
    assert_eq!(index_paths(&session, "files"), strings(&["host1955.md"]));
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["host1955.md", "hosted1955.md"])
    );

    // The move stopped after its rename. Once its lock is free, the host's
    // retry repairs the old path, and the next sweep settles both spellings.
    drop(active_move);
    assert_eq!(
        session.repair_or_contain_path("host1955.md").unwrap(),
        TaskIndexRepairOutcome::Repaired
    );
    assert_eq!(vault_tasks(&session), strings(&["hosted1955.md: one"]));
    assert_eq!(index_paths(&session, "files"), strings(&["hosted1955.md"]));
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
}

/// The files the Files tree reaches from the root, walking each folder's
/// listing as the tree does.
fn tree_files(session: &VaultSession) -> Vec<String> {
    let cancel = CancelToken::new();
    let mut folders = vec![String::new()];
    let mut files = Vec::new();
    while let Some(folder) = folders.pop() {
        let page = session
            .list_dir_children_page(&folder, Paging::first(50), &cancel)
            .unwrap();
        folders.extend(page.dirs.into_iter().map(|dir| dir.path));
        files.extend(page.files.into_iter().map(|file| file.path));
    }
    files.sort();
    files
}

/// 46-03 red team round 2, nit 5, and round 3, finding 1: a folder lookup
/// that fails in the sweep's bind step moves none of that folder's rows,
/// and nothing else fails. The note binds to its stored spelling and its
/// markers clear. The stored folder gets its row, since the note's own
/// lookup answered with it, so the Files tree reaches the note; the old
/// folder's row stays, empty, and the next scan removes it. Before round 2
/// the failed folder lookup failed the whole bind, and the marker's repair
/// with it; before round 3 the stored folder had no row until a scan, so
/// the tree did not reach the note.
#[test]
fn a_folder_lookup_that_fails_in_the_bind_step_leaves_the_note_in_the_files_tree() {
    let (_tmp, provider, session) = one_alias_vault_holding(
        "dossier1955/Note.md",
        "Dossier1955/Note.md",
        &[("dossier1955/Note.md", "- [ ] one\n".as_bytes())],
    );
    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "UPDATE files SET path = 'Dossier1955/Note.md' WHERE path = 'dossier1955/Note.md'",
            [],
        )
        .unwrap();
        conn.execute(
            "UPDATE dirs SET path = 'Dossier1955', name = 'Dossier1955'
             WHERE path = 'dossier1955'",
            [],
        )
        .unwrap();
    }
    plant_marker(&session, "Dossier1955/Note.md", true);
    plant_marker(&session, "dossier1955/Note.md", true);
    *provider.lookup_fails_for.lock().unwrap() = Some("Dossier1955");

    assert_eq!(
        vault_tasks(&session),
        strings(&["dossier1955/Note.md: one"])
    );
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["dossier1955/Note.md"])
    );
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
    assert_eq!(
        index_paths(&session, "dirs"),
        strings(&["Dossier1955", "dossier1955"])
    );
    assert_eq!(tree_files(&session), strings(&["dossier1955/Note.md"]));

    session.scan_initial(&CancelToken::new()).unwrap();

    assert_eq!(index_paths(&session, "dirs"), strings(&["dossier1955"]));
    assert_eq!(tree_files(&session), strings(&["dossier1955/Note.md"]));
}

/// 46-03 red team round 3, finding 2: below a folder whose lookup failed,
/// a folder the volume answers with the stored folder moves from the
/// spelling its rows stand under, the failed folder's. The failed folder's
/// row stays, empty, until a scan, and the moved folder's row goes under
/// the stored folder. Before, the bind step built the folder's old path
/// from the stored spelling of the folder above, which no row held, so
/// nothing moved and the index held two folder trees until a scan.
#[test]
fn a_folder_below_a_failed_folder_lookup_moves_from_the_spelling_it_stands_under() {
    let (_tmp, provider, session) = one_alias_vault_holding(
        "case1955/deep1955/Note.md",
        "Case1955/Deep1955/Note.md",
        &[("case1955/deep1955/Note.md", "- [ ] one\n".as_bytes())],
    );
    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "UPDATE files SET path = 'Case1955/Deep1955/Note.md'
             WHERE path = 'case1955/deep1955/Note.md'",
            [],
        )
        .unwrap();
        conn.execute(
            "UPDATE dirs SET path = 'Case1955', name = 'Case1955' WHERE path = 'case1955'",
            [],
        )
        .unwrap();
        conn.execute(
            "UPDATE dirs SET path = 'Case1955/Deep1955', parent_path = 'Case1955',
                             name = 'Deep1955'
             WHERE path = 'case1955/deep1955'",
            [],
        )
        .unwrap();
    }
    plant_marker(&session, "Case1955/Deep1955/Note.md", true);
    plant_marker(&session, "case1955/deep1955/Note.md", true);
    *provider.lookup_fails_for.lock().unwrap() = Some("Case1955");

    assert_eq!(
        vault_tasks(&session),
        strings(&["case1955/deep1955/Note.md: one"])
    );
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["case1955/deep1955/Note.md"])
    );
    assert_eq!(index_paths(&session, "text_write_intents"), no_markers());
    assert_eq!(
        index_paths(&session, "dirs"),
        strings(&["Case1955", "case1955", "case1955/deep1955"])
    );
    assert_eq!(
        tree_files(&session),
        strings(&["case1955/deep1955/Note.md"])
    );

    session.scan_initial(&CancelToken::new()).unwrap();

    assert_eq!(
        index_paths(&session, "dirs"),
        strings(&["case1955", "case1955/deep1955"])
    );
}

/// The index as a mover left it that stopped after the volume applied its
/// case-only rename of the root folder `old` to `stored`: every row under
/// the folder, and the folder's own, under the old spelling.
fn index_under_old_folder_spelling(session: &VaultSession, stored: &str, old: &str) {
    let conn = session.conn.lock().unwrap();
    let under = "substr(path, 1, length(?1) + 1) = ?1 || '/'";
    conn.execute(
        &format!("UPDATE files SET path = ?2 || substr(path, length(?1) + 1) WHERE {under}"),
        rusqlite::params![stored, old],
    )
    .unwrap();
    conn.execute(
        &format!(
            "UPDATE dirs SET path = ?2 || substr(path, length(?1) + 1),
                             parent_path = ?2 || substr(parent_path, length(?1) + 1)
             WHERE {under}"
        ),
        rusqlite::params![stored, old],
    )
    .unwrap();
    conn.execute(
        "UPDATE dirs SET path = ?2, name = ?2 WHERE path = ?1",
        rusqlite::params![stored, old],
    )
    .unwrap();
}

/// The id of the `dirs` row at `path`.
fn dir_id(session: &VaultSession, path: &str) -> i64 {
    session
        .conn
        .lock()
        .unwrap()
        .query_row(
            "SELECT id FROM dirs WHERE path = ?1",
            rusqlite::params![path],
            |row| row.get(0),
        )
        .unwrap()
}

/// 46-03 Codex round 1: a scoped repair binds one note of a folder whose
/// case-only rename stopped, and its sibling stays in the Files tree: the
/// old folder's row stays while a file stands under it. When the sibling
/// binds too, the old row goes, and one folder row stands, under the
/// stored spelling, with the old row's id. Before, the first note's bind
/// moved the whole folder's rows, and the sibling, still under the old
/// spelling, had no folder row to list it until a sweep or a scan.
#[test]
fn a_scoped_repair_in_a_case_renamed_folder_keeps_the_sibling_in_the_files_tree() {
    let (_tmp, _provider, session) = one_alias_vault_holding(
        "pair1955/A.md",
        "Pair1955/A.md",
        &[
            ("pair1955/A.md", "- [ ] a\n".as_bytes()),
            ("pair1955/B.md", "- [ ] b\n".as_bytes()),
        ],
    );
    index_under_old_folder_spelling(&session, "pair1955", "Pair1955");
    let folder_id = dir_id(&session, "Pair1955");
    plant_marker(&session, "Pair1955/A.md", false);
    plant_marker(&session, "Pair1955/B.md", false);

    session.note_tasks("Pair1955/A.md", 50).unwrap();

    let after_one = strings(&["Pair1955/B.md", "pair1955/A.md"]);
    assert_eq!(index_paths(&session, "files"), after_one);
    assert_eq!(tree_files(&session), after_one);

    session.note_tasks("Pair1955/B.md", 50).unwrap();

    let after_both = strings(&["pair1955/A.md", "pair1955/B.md"]);
    assert_eq!(index_paths(&session, "files"), after_both);
    assert_eq!(tree_files(&session), after_both);
    assert_eq!(index_paths(&session, "dirs"), strings(&["pair1955"]));
    assert_eq!(dir_id(&session, "pair1955"), folder_id);
}

/// 46-03 Codex round 1, with the sibling in a subfolder and both orders of
/// binding: every note stays in the Files tree after each bind, a subfolder
/// with no file left under its old spelling moves at once, and after both
/// binds only the stored folders' rows stand, with the old rows' ids.
#[test]
fn a_scoped_repair_in_a_case_renamed_folder_keeps_a_nested_sibling_in_the_files_tree() {
    let orders = [
        ["Nest1955/A.md", "Nest1955/Sub/B.md"],
        ["Nest1955/Sub/B.md", "Nest1955/A.md"],
    ];
    for order in orders {
        let (_tmp, _provider, session) = one_alias_vault_holding(
            "nest1955/A.md",
            "Nest1955/A.md",
            &[
                ("nest1955/A.md", "- [ ] a\n".as_bytes()),
                ("nest1955/Sub/B.md", "- [ ] b\n".as_bytes()),
            ],
        );
        index_under_old_folder_spelling(&session, "nest1955", "Nest1955");
        let folder_id = dir_id(&session, "Nest1955");
        let subfolder_id = dir_id(&session, "Nest1955/Sub");
        for path in order {
            plant_marker(&session, path, false);
        }

        session.note_tasks(order[0], 50).unwrap();

        let after_one = if order[0] == "Nest1955/A.md" {
            strings(&["Nest1955/Sub/B.md", "nest1955/A.md"])
        } else {
            strings(&["Nest1955/A.md", "nest1955/Sub/B.md"])
        };
        assert_eq!(tree_files(&session), after_one, "{order:?}");

        session.note_tasks(order[1], 50).unwrap();

        assert_eq!(
            tree_files(&session),
            strings(&["nest1955/A.md", "nest1955/Sub/B.md"]),
            "{order:?}"
        );
        assert_eq!(
            index_paths(&session, "dirs"),
            strings(&["nest1955", "nest1955/Sub"]),
            "{order:?}"
        );
        assert_eq!(dir_id(&session, "nest1955"), folder_id, "{order:?}");
        assert_eq!(dir_id(&session, "nest1955/Sub"), subfolder_id, "{order:?}");
    }
}

/// 46-03 Codex round 1: in a vault-wide sweep, a note whose own lookup
/// fails keeps its row under the old folder spelling and its marker, and
/// the Files tree still reaches it, because the old folder's row stays
/// while a file stands under it. Its sibling binds to the stored folder.
/// Before, the sibling's bind moved the whole folder's rows, and the note
/// whose lookup failed had no folder row to list it until a scan.
#[test]
fn a_note_whose_lookup_fails_in_a_sweep_stays_in_the_files_tree_beside_its_bound_sibling() {
    let (_tmp, provider, session) = one_alias_vault_holding(
        "sib1955/A.md",
        "Sib1955/A.md",
        &[
            ("sib1955/A.md", "- [ ] a\n".as_bytes()),
            ("sib1955/B.md", "- [ ] b\n".as_bytes()),
        ],
    );
    index_under_old_folder_spelling(&session, "sib1955", "Sib1955");
    plant_marker(&session, "Sib1955/A.md", false);
    plant_marker(&session, "Sib1955/B.md", false);
    *provider.lookup_fails_for.lock().unwrap() = Some("Sib1955/B.md");

    let _ = vault_tasks(&session);

    let reached = strings(&["Sib1955/B.md", "sib1955/A.md"]);
    assert_eq!(index_paths(&session, "files"), reached);
    assert_eq!(tree_files(&session), reached);
    assert_eq!(
        index_paths(&session, "text_write_intents"),
        strings(&["Sib1955/B.md"])
    );
}

/// Respell the `files` row at `stored` as `old`.
fn respell_file_row(session: &VaultSession, stored: &str, old: &str) {
    let changed = session
        .conn
        .lock()
        .unwrap()
        .execute(
            "UPDATE files SET path = ?2 WHERE path = ?1",
            rusqlite::params![stored, old],
        )
        .unwrap();
    assert_eq!(changed, 1, "premise: a files row stands at {stored}");
}

/// Respell the `dirs` row at `stored` as `old`, with the parent and name
/// that spelling gives.
fn respell_dir_row(session: &VaultSession, stored: &str, old: &str) {
    let (parent, name) = match old.rfind('/') {
        Some(idx) => (&old[..idx], &old[idx + 1..]),
        None => ("", old),
    };
    let changed = session
        .conn
        .lock()
        .unwrap()
        .execute(
            "UPDATE dirs SET path = ?2, parent_path = ?3, name = ?4 WHERE path = ?1",
            rusqlite::params![stored, old, parent, name],
        )
        .unwrap();
    assert_eq!(changed, 1, "premise: a dirs row stands at {stored}");
}

/// 46-03, the lead's review of Codex round 1's fix: a folder that moves
/// below one whose row stayed carries the folders beneath it to the stored
/// spelling, and the walk goes on from there. The folder above stays once
/// because its lookup fails and once because a sibling note stands under
/// it. Before, the walk went on under the spelling that stayed, looked for
/// the deepest folder where no row stood, and left it under its old
/// spelling, empty, beside the stored folder's new row until a scan.
#[test]
fn a_folder_that_moves_below_one_that_stayed_takes_the_folders_beneath_it_along() {
    for sibling_stays in [false, true] {
        let mut files: Vec<(&str, &[u8])> =
            vec![("tri1955/b1955/c1955/Note.md", "- [ ] one\n".as_bytes())];
        if sibling_stays {
            files.push(("tri1955/Other.md", "# other\n".as_bytes()));
        }
        let (_tmp, provider, session) = one_alias_vault_holding(
            "tri1955/b1955/c1955/Note.md",
            "Tri1955/B1955/C1955/Note.md",
            &files,
        );
        respell_file_row(
            &session,
            "tri1955/b1955/c1955/Note.md",
            "Tri1955/B1955/C1955/Note.md",
        );
        if sibling_stays {
            respell_file_row(&session, "tri1955/Other.md", "Tri1955/Other.md");
        } else {
            *provider.lookup_fails_for.lock().unwrap() = Some("Tri1955");
        }
        respell_dir_row(&session, "tri1955", "Tri1955");
        respell_dir_row(&session, "tri1955/b1955", "Tri1955/B1955");
        respell_dir_row(&session, "tri1955/b1955/c1955", "Tri1955/B1955/C1955");
        let deepest_id = dir_id(&session, "Tri1955/B1955/C1955");
        plant_marker(&session, "Tri1955/B1955/C1955/Note.md", false);

        session
            .note_tasks("Tri1955/B1955/C1955/Note.md", 50)
            .unwrap();

        let mut dirs = strings(&["Tri1955", "tri1955", "tri1955/b1955"]);
        dirs.push("tri1955/b1955/c1955".to_string());
        assert_eq!(
            index_paths(&session, "dirs"),
            dirs,
            "sibling stays: {sibling_stays}"
        );
        assert_eq!(
            dir_id(&session, "tri1955/b1955/c1955"),
            deepest_id,
            "sibling stays: {sibling_stays}"
        );
        let mut reached = strings(&["tri1955/b1955/c1955/Note.md"]);
        if sibling_stays {
            reached.insert(0, "Tri1955/Other.md".to_string());
        }
        assert_eq!(
            tree_files(&session),
            reached,
            "sibling stays: {sibling_stays}"
        );
    }
}

/// 46-03, the lead's review of Codex round 1's fix: a path that binds
/// through an in-vault junction to a folder the scan skips (a dot folder)
/// gives that folder no `dirs` row: the stored folders get rows only down
/// to the first dot folder. Before, every bind wrote them, and the Files
/// tree showed the skipped folder until a scan. Since Codex round 5 the
/// junction's own row goes too, once no note stands under it, as a scan,
/// which gives a link no row, leaves it; before, it stayed until a scan.
#[cfg(windows)]
#[test]
fn a_bind_through_a_junction_to_a_skipped_folder_gives_it_no_folder_row() {
    let (tmp, session) = make_vault(|provider| {
        provider.write_file("hall1955/x.md", b"# x\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    // `hall1955` went elsewhere outside Slate, and a junction to a dot
    // folder, which the scan skips, took its name.
    let root = tmp.path();
    std::fs::rename(root.join("hall1955"), root.join("gone1955")).unwrap();
    std::fs::create_dir(root.join(".hid1955")).unwrap();
    std::fs::write(root.join(".hid1955").join("x.md"), b"# x\n").unwrap();
    std::fs::create_dir(root.join("hall1955")).unwrap();
    crate::vault::test_support::junction(&root.join("hall1955"), &root.join(".hid1955"));
    assert_eq!(
        session.canonical_path("hall1955/x.md").unwrap().as_deref(),
        Some(".hid1955/x.md")
    );
    assert_eq!(index_paths(&session, "dirs"), strings(&["hall1955"]));
    plant_marker(&session, "hall1955/x.md", false);

    let _ = session.tasks_in_vault(crate::TaskFilter::default(), Paging::first(50));

    assert!(index_paths(&session, "dirs").is_empty());
}

/// 46-03 Codex round 2: a junction to a dot folder below a folder whose
/// case-only rename the index never recorded. The case-renamed folder's
/// rows move to its stored spelling, and the stored folders get rows only
/// down to the first dot folder, which the scan never lists. Before, the
/// move set the bind step to write the whole stored folder chain, dot
/// folder included, and the Files tree listed it until a scan.
#[cfg(windows)]
#[test]
fn a_bind_through_a_junction_to_a_dot_folder_below_a_renamed_folder_gives_it_no_row() {
    let (tmp, session) = make_vault(|provider| {
        provider
            .write_file("Top1955/Hall1955/x.md", b"# x\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    // `Top1955` became `top1955` outside Slate, and a junction to a dot
    // folder beside it, which the scan skips, took `Hall1955`'s name.
    let root = tmp.path();
    std::fs::rename(root.join("Top1955"), root.join("top1955")).unwrap();
    let top = root.join("top1955");
    std::fs::rename(top.join("Hall1955"), top.join("gone1955")).unwrap();
    std::fs::create_dir(top.join(".hid1955")).unwrap();
    std::fs::write(top.join(".hid1955").join("x.md"), b"# x\n").unwrap();
    std::fs::create_dir(top.join("Hall1955")).unwrap();
    crate::vault::test_support::junction(&top.join("Hall1955"), &top.join(".hid1955"));
    assert_eq!(
        session
            .canonical_path("Top1955/Hall1955/x.md")
            .unwrap()
            .as_deref(),
        Some("top1955/.hid1955/x.md")
    );
    assert_eq!(
        index_paths(&session, "dirs"),
        strings(&["Top1955", "Top1955/Hall1955"])
    );
    plant_marker(&session, "Top1955/Hall1955/x.md", false);

    let _ = session.tasks_in_vault(crate::TaskFilter::default(), Paging::first(50));

    // The bind ran: the row under the alias is gone.
    let files = index_paths(&session, "files");
    assert!(
        !files.contains(&"Top1955/Hall1955/x.md".to_string()),
        "{files:?}"
    );
    let dirs = index_paths(&session, "dirs");
    assert!(dirs.contains(&"top1955".to_string()), "{dirs:?}");
    assert!(
        !dirs.iter().any(|dir| dir.starts_with("top1955/.hid1955")),
        "{dirs:?}"
    );
}

/// 46-03 Codex round 3: below a junction to a dot folder, a folder the
/// volume answers through the junction moves nowhere, and no row is written
/// at or under the dot folder. Since Codex round 5 the junction and every
/// folder below it are decided with no lookup, and their rows go once no
/// note stands under them, as a scan leaves them. Run once with the
/// case-renamed folder's rows moving and once with a sibling note keeping
/// them. Before, the folder below the junction answered as an alias of
/// the dot folder's subfolder, and its row moved under the dot folder,
/// beneath a parent with no row.
#[cfg(windows)]
#[test]
fn a_bind_below_a_junction_to_a_dot_folder_moves_no_row_under_the_dot_folder() {
    for with_sibling in [false, true] {
        let (tmp, session) = make_vault(|provider| {
            provider
                .write_file("Deck1955/Hall1955/Sub1955/x.md", b"# x\n")
                .unwrap();
            if with_sibling {
                provider
                    .write_file("Deck1955/Side.md", b"# side\n")
                    .unwrap();
            }
        });
        session.scan_initial(&CancelToken::new()).unwrap();
        // `Deck1955` became `deck1955` outside Slate, and a junction to a
        // dot folder beside it, which the scan skips, took `Hall1955`'s
        // name. The dot folder holds `sub1955/x.md`.
        let root = tmp.path();
        std::fs::rename(root.join("Deck1955"), root.join("deck1955")).unwrap();
        let deck = root.join("deck1955");
        std::fs::rename(deck.join("Hall1955"), deck.join("gone1955")).unwrap();
        std::fs::create_dir_all(deck.join(".hid1955").join("sub1955")).unwrap();
        let hidden_note = deck.join(".hid1955").join("sub1955").join("x.md");
        std::fs::write(hidden_note, b"# x\n").unwrap();
        std::fs::create_dir(deck.join("Hall1955")).unwrap();
        crate::vault::test_support::junction(&deck.join("Hall1955"), &deck.join(".hid1955"));
        let stored = |path: &str| session.canonical_path(path).unwrap();
        assert_eq!(
            stored("Deck1955/Hall1955/Sub1955/x.md").as_deref(),
            Some("deck1955/.hid1955/sub1955/x.md")
        );
        assert_eq!(
            stored("Deck1955/Hall1955/Sub1955").as_deref(),
            Some("deck1955/.hid1955/sub1955")
        );
        plant_marker(&session, "Deck1955/Hall1955/Sub1955/x.md", false);

        let _ = session.tasks_in_vault(crate::TaskFilter::default(), Paging::first(50));

        // The bind ran: the row under the alias is gone.
        let files = index_paths(&session, "files");
        assert!(
            !files.contains(&"Deck1955/Hall1955/Sub1955/x.md".to_string()),
            "with sibling {with_sibling}: {files:?}"
        );
        let dirs = index_paths(&session, "dirs");
        assert!(
            dirs.contains(&"deck1955".to_string()),
            "with sibling {with_sibling}: {dirs:?}"
        );
        assert!(
            !dirs.iter().any(|dir| dir.starts_with("deck1955/.hid1955")),
            "with sibling {with_sibling}: {dirs:?}"
        );
        // Every row outside a dot folder is reached. The repair's row
        // under the dot folder is older than 46-03 and left to the scan.
        let listed: Vec<String> = files
            .into_iter()
            .filter(|path| !path.split('/').any(|part| part.starts_with('.')))
            .collect();
        assert_eq!(tree_files(&session), listed, "with sibling {with_sibling}");
    }
}

/// 46-03 Codex round 4: a junction whose target lies deeper than the
/// junction's own name changes the bound path's depth. The bind step walks
/// every folder of the alias path, whatever the stored path's depth, so a
/// case-renamed folder above the junction still moves, or stays for a note
/// under it, and the stored folders get their rows down to the bound note's
/// folder. Run once with
/// the renamed folder's rows moving and once with a sibling note keeping
/// them. Before, a path whose depth changed skipped the walk: the old
/// folder's rows stayed after its only note bound, and the stored folders
/// had no row, so the Files tree did not reach the bound note until a scan.
#[cfg(windows)]
#[test]
fn a_bind_through_a_junction_that_changes_the_depth_keeps_the_note_in_the_files_tree() {
    for with_sibling in [false, true] {
        let (tmp, session) = make_vault(|provider| {
            provider
                .write_file("Deck1955/Hall1955/x.md", b"# x\n")
                .unwrap();
            if with_sibling {
                provider
                    .write_file("Deck1955/Side.md", b"# side\n")
                    .unwrap();
            }
        });
        session.scan_initial(&CancelToken::new()).unwrap();
        // `Deck1955` became `deck1955` outside Slate, `Hall1955` moved with
        // its note to `deck1955/Target1955/Deep1955`, and a junction to that
        // folder took `Hall1955`'s name.
        let root = tmp.path();
        std::fs::rename(root.join("Deck1955"), root.join("deck1955")).unwrap();
        let deck = root.join("deck1955");
        let deep = deck.join("Target1955").join("Deep1955");
        std::fs::create_dir(deck.join("Target1955")).unwrap();
        std::fs::rename(deck.join("Hall1955"), &deep).unwrap();
        std::fs::create_dir(deck.join("Hall1955")).unwrap();
        crate::vault::test_support::junction(&deck.join("Hall1955"), &deep);
        let stored = |path: &str| session.canonical_path(path).unwrap();
        assert_eq!(stored("Deck1955").as_deref(), Some("deck1955"));
        assert_eq!(
            stored("Deck1955/Hall1955/x.md").as_deref(),
            Some("deck1955/Target1955/Deep1955/x.md")
        );
        plant_marker(&session, "Deck1955/Hall1955/x.md", false);

        session.note_tasks("Deck1955/Hall1955/x.md", 50).unwrap();

        // The bind ran: the note's row stands under the stored spelling
        // only, and its marker is settled.
        let mut files = strings(&["deck1955/Target1955/Deep1955/x.md"]);
        if with_sibling {
            files.insert(0, "Deck1955/Side.md".to_string());
        }
        assert_eq!(
            index_paths(&session, "files"),
            files,
            "with sibling {with_sibling}"
        );
        assert_eq!(
            index_paths(&session, "text_write_intents"),
            no_markers(),
            "with sibling {with_sibling}"
        );
        // Every note is reached by walking the Files tree, and a row under
        // the old spelling stays only while a note stands under it.
        assert_eq!(tree_files(&session), files, "with sibling {with_sibling}");
        let dirs = index_paths(&session, "dirs");
        assert_eq!(
            dirs.iter().any(|dir| dir.starts_with("Deck1955")),
            with_sibling,
            "{dirs:?}"
        );
    }
}

/// A scanned vault holding `notes`, each `# n`, whose `deck1955/Hall1955`
/// then moved outside Slate to the folder `target` names (the vault root
/// when it names none), and a junction to that folder took `Hall1955`'s
/// name. With `renamed`, `Deck1955` first became `deck1955`, a case-only
/// rename the index never recorded.
#[cfg(windows)]
fn hall_through_a_junction(
    notes: &[&str],
    renamed: bool,
    target: &[&str],
) -> (tempfile::TempDir, VaultSession) {
    through_a_junction(notes, renamed, &["deck1955", "Hall1955"], target)
}

/// As `hall_through_a_junction`, for the folder `folder` names, spelled
/// as it stands after the rename.
#[cfg(windows)]
fn through_a_junction(
    notes: &[&str],
    renamed: bool,
    folder: &[&str],
    target: &[&str],
) -> (tempfile::TempDir, VaultSession) {
    let (tmp, session) = make_vault(|provider| {
        for note in notes {
            provider.write_file(note, b"# n\n").unwrap();
        }
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let root = tmp.path();
    if renamed {
        std::fs::rename(root.join("Deck1955"), root.join("deck1955")).unwrap();
    }
    let hall = folder
        .iter()
        .fold(root.to_path_buf(), |path, part| path.join(part));
    let to = target
        .iter()
        .fold(root.to_path_buf(), |path, part| path.join(part));
    if target.is_empty() {
        for entry in std::fs::read_dir(&hall).unwrap() {
            let entry = entry.unwrap();
            std::fs::rename(entry.path(), root.join(entry.file_name())).unwrap();
        }
        std::fs::remove_dir(&hall).unwrap();
    } else {
        std::fs::create_dir_all(to.parent().unwrap()).unwrap();
        std::fs::rename(&hall, &to).unwrap();
    }
    std::fs::create_dir(&hall).unwrap();
    crate::vault::test_support::junction(&hall, &to);
    (tmp, session)
}

/// Bind the note at `path` in a scoped repair: a marker under it, then the
/// note's own task query.
#[cfg(windows)]
fn bind_one(session: &VaultSession, path: &str) {
    plant_marker(session, path, false);
    session.note_tasks(path, 50).unwrap();
}

/// The `dirs` rows a full scan of the vault gives, scanning now. The facts
/// compare a bind's rows with it only in vaults with no folder beneath a
/// link's target off the stored path: the bind gives such a folder no row,
/// and the next scan lists it (Codex round 6, deferred to #1955).
#[cfg(windows)]
fn dirs_a_scan_gives(session: &VaultSession) -> Vec<String> {
    session.scan_initial(&CancelToken::new()).unwrap();
    index_paths(session, "dirs")
}

/// The folders the Files tree reaches from the root, walking each folder's
/// listing as the tree does.
#[cfg(windows)]
fn tree_dirs(session: &VaultSession) -> Vec<String> {
    let cancel = CancelToken::new();
    let mut folders = vec![String::new()];
    let mut reached = Vec::new();
    while let Some(folder) = folders.pop() {
        let page = session
            .list_dir_children_page(&folder, Paging::first(50), &cancel)
            .unwrap();
        for dir in page.dirs {
            reached.push(dir.path.clone());
            folders.push(dir.path);
        }
    }
    reached.sort();
    reached
}

/// The id of the `dirs` row at `path`, if one stands.
#[cfg(windows)]
fn dir_id_if_any(session: &VaultSession, path: &str) -> Option<i64> {
    use rusqlite::OptionalExtension as _;
    session
        .conn
        .lock()
        .unwrap()
        .query_row(
            "SELECT id FROM dirs WHERE path = ?1",
            rusqlite::params![path],
            |row| row.get(0),
        )
        .optional()
        .unwrap()
}

/// 46-03 Codex round 5: a junction can take the bound path out of the
/// subtree of a folder whose case-only rename the index never recorded.
/// `Deck1955` became `deck1955`, `Hall1955` moved to `Other1955/Target1955`
/// and a junction to it took `Hall1955`'s name. Binding the folder's only
/// note leaves the `dirs` rows a scan gives: `Deck1955`'s row moves to
/// `deck1955`, the junction keeps none, and the target's folders have
/// theirs. Before, `Deck1955` was judged by the stored path's first folder,
/// `Other1955`, so its rows stayed under the old spelling until a scan.
#[cfg(windows)]
#[test]
fn a_bind_through_a_junction_out_of_a_renamed_folder_leaves_the_rows_a_scan_gives() {
    let (_tmp, session) = hall_through_a_junction(
        &["Deck1955/Hall1955/x.md"],
        true,
        &["Other1955", "Target1955"],
    );
    let stored = |path: &str| session.canonical_path(path).unwrap();
    assert_eq!(
        stored("Deck1955/Hall1955/x.md").as_deref(),
        Some("Other1955/Target1955/x.md")
    );

    bind_one(&session, "Deck1955/Hall1955/x.md");

    let bound = index_paths(&session, "dirs");
    assert_eq!(
        tree_files(&session),
        strings(&["Other1955/Target1955/x.md"])
    );
    assert_eq!(dirs_a_scan_gives(&session), bound);
}

/// 46-03 Codex round 5, with the junction leading to the vault root: the
/// bound path has no folder, and the bind still leaves the `dirs` rows a
/// scan gives. Before, a stored path with no folder returned before the
/// walk, so every row under `Deck1955` stayed until a scan.
#[cfg(windows)]
#[test]
fn a_bind_through_a_junction_to_the_vault_root_leaves_the_rows_a_scan_gives() {
    let (_tmp, session) = hall_through_a_junction(&["Deck1955/Hall1955/x.md"], true, &[]);
    let stored = |path: &str| session.canonical_path(path).unwrap();
    assert_eq!(stored("Deck1955/Hall1955/x.md").as_deref(), Some("x.md"));

    bind_one(&session, "Deck1955/Hall1955/x.md");

    let bound = index_paths(&session, "dirs");
    assert_eq!(tree_files(&session), strings(&["x.md"]));
    assert_eq!(dirs_a_scan_gives(&session), bound);
}

/// 46-03 Codex round 5, with a second note left unbound in the renamed
/// folder: `Deck1955` keeps its row while `y.md` stands under it, so the
/// Files tree reaches both notes, and the junction's row goes. Once `y.md`
/// binds too, nothing is left under `Deck1955`, and the `dirs` rows are
/// the ones a scan gives. Between the binds they cannot be: the scan lists
/// `deck1955`, and `y.md`'s row still stands under `Deck1955`.
#[cfg(windows)]
#[test]
fn a_note_left_in_the_renamed_folder_keeps_it_until_that_note_binds_too() {
    let (_tmp, session) = hall_through_a_junction(
        &["Deck1955/Hall1955/x.md", "Deck1955/y.md"],
        true,
        &["Other1955", "Target1955"],
    );

    bind_one(&session, "Deck1955/Hall1955/x.md");

    assert_eq!(
        index_paths(&session, "dirs"),
        strings(&["Deck1955", "Other1955", "Other1955/Target1955"])
    );
    assert_eq!(
        tree_files(&session),
        strings(&["Deck1955/y.md", "Other1955/Target1955/x.md"])
    );

    bind_one(&session, "Deck1955/y.md");

    let bound = index_paths(&session, "dirs");
    assert_eq!(
        tree_files(&session),
        strings(&["Other1955/Target1955/x.md", "deck1955/y.md"])
    );
    assert_eq!(dirs_a_scan_gives(&session), bound);
}

/// 46-03 Codex round 5, with a second note left unbound under the
/// junction's name: `Deck1955/Hall1955` keeps its row while `z.md` stands
/// under it, and `Inner1955`, emptied below it, goes at once; each folder
/// at or below a link is decided on its own. Once `z.md` binds, the `dirs`
/// rows are the ones a scan gives.
#[cfg(windows)]
#[test]
fn an_emptied_folder_below_the_junction_goes_while_a_sibling_keeps_its_parent() {
    let (_tmp, session) = hall_through_a_junction(
        &["Deck1955/Hall1955/Inner1955/x.md", "Deck1955/Hall1955/z.md"],
        true,
        &["Other1955", "Target1955"],
    );

    bind_one(&session, "Deck1955/Hall1955/Inner1955/x.md");

    let mut dirs = strings(&["Deck1955", "Deck1955/Hall1955", "Other1955"]);
    dirs.push("Other1955/Target1955".to_string());
    dirs.push("Other1955/Target1955/Inner1955".to_string());
    assert_eq!(index_paths(&session, "dirs"), dirs);
    let mut reached = strings(&["Deck1955/Hall1955/z.md"]);
    reached.push("Other1955/Target1955/Inner1955/x.md".to_string());
    assert_eq!(tree_files(&session), reached);

    bind_one(&session, "Deck1955/Hall1955/z.md");

    let bound = index_paths(&session, "dirs");
    let mut reached = strings(&["Other1955/Target1955/Inner1955/x.md"]);
    reached.push("Other1955/Target1955/z.md".to_string());
    assert_eq!(tree_files(&session), reached);
    assert_eq!(dirs_a_scan_gives(&session), bound);
}

/// 46-03 Codex round 5, with no case-only rename: `deck1955/Hall1955`
/// moved to `Other1955/Target1955`, and a junction to it took its name.
/// The junction's row goes once no note stands under it, since a scan
/// gives a link no row, and `deck1955` keeps its row and its id. Before,
/// the junction's row stayed until a scan.
#[cfg(windows)]
#[test]
fn a_junction_that_took_a_folders_name_loses_its_row_once_nothing_stands_under_it() {
    let (_tmp, session) = hall_through_a_junction(
        &["deck1955/Hall1955/x.md"],
        false,
        &["Other1955", "Target1955"],
    );
    let stored = |path: &str| session.canonical_path(path).unwrap();
    assert_eq!(
        stored("deck1955/Hall1955/x.md").as_deref(),
        Some("Other1955/Target1955/x.md")
    );
    let deck_id = dir_id(&session, "deck1955");

    bind_one(&session, "deck1955/Hall1955/x.md");

    let bound = index_paths(&session, "dirs");
    assert_eq!(dir_id_if_any(&session, "deck1955"), Some(deck_id));
    assert_eq!(
        tree_files(&session),
        strings(&["Other1955/Target1955/x.md"])
    );
    assert_eq!(dirs_a_scan_gives(&session), bound);
}

/// 46-03 Codex round 5: the case-renamed folder's row keeps its id when a
/// bind through the junction moves it to the stored spelling, as the Mac's
/// file tree keys its folder nodes on the id. Before, it did not move.
#[cfg(windows)]
#[test]
fn a_renamed_folder_a_junction_leads_out_of_keeps_its_id_through_the_move() {
    let (_tmp, session) = hall_through_a_junction(
        &["Deck1955/Hall1955/x.md"],
        true,
        &["Other1955", "Target1955"],
    );
    let deck_id = dir_id(&session, "Deck1955");

    bind_one(&session, "Deck1955/Hall1955/x.md");

    assert_eq!(dir_id_if_any(&session, "deck1955"), Some(deck_id));
}

/// 46-03 Codex round 5, the lead's ruling: a link settles every folder
/// below it. Each alias folder below the junction stands under a link by
/// its own spelling, so it is decided with no lookup, one at a time: a
/// folder a note still stands under keeps its row, and one emptied below
/// it goes. Here `Inner1955` keeps `w.md`, unbound, and `Deep1955` goes;
/// once `w.md` binds, the `dirs` rows are the ones a scan gives. (A folder
/// the target lacks cannot lie on a bound path: the path's own lookup
/// answered, so every folder on it is there.)
#[cfg(windows)]
#[test]
fn each_folder_below_a_junction_goes_once_no_note_stands_under_it() {
    let (_tmp, session) = hall_through_a_junction(
        &[
            "Deck1955/Hall1955/Inner1955/Deep1955/x.md",
            "Deck1955/Hall1955/Inner1955/w.md",
        ],
        true,
        &["Other1955", "Target1955"],
    );

    bind_one(&session, "Deck1955/Hall1955/Inner1955/Deep1955/x.md");

    let mut dirs = strings(&["Deck1955", "Deck1955/Hall1955"]);
    dirs.push("Deck1955/Hall1955/Inner1955".to_string());
    dirs.push("Other1955".to_string());
    dirs.push("Other1955/Target1955".to_string());
    dirs.push("Other1955/Target1955/Inner1955".to_string());
    dirs.push("Other1955/Target1955/Inner1955/Deep1955".to_string());
    assert_eq!(index_paths(&session, "dirs"), dirs);
    assert_eq!(tree_dirs(&session), dirs);

    bind_one(&session, "Deck1955/Hall1955/Inner1955/w.md");

    let bound = index_paths(&session, "dirs");
    assert_eq!(tree_dirs(&session), bound);
    let mut reached = strings(&["Other1955/Target1955/Inner1955/Deep1955/x.md"]);
    reached.push("Other1955/Target1955/Inner1955/w.md".to_string());
    assert_eq!(tree_files(&session), reached);
    assert_eq!(dirs_a_scan_gives(&session), bound);
}

/// 46-03 Codex round 5, the lead's ruling: a folder that moves off the
/// stored path gets its parent's row too. `Deck1955` keeps `y.md`, unbound,
/// and `Mid1955`, emptied, moves to `deck1955/Mid1955`; `deck1955` gets a
/// row, so the Files tree reaches every folder row. Once `y.md` binds,
/// `Deck1955`'s row takes `deck1955`'s path, and the `dirs` rows are the
/// ones a scan gives.
#[cfg(windows)]
#[test]
fn a_folder_that_moves_off_the_stored_path_gets_its_parents_row() {
    let (_tmp, session) = through_a_junction(
        &["Deck1955/Mid1955/Hall1955/x.md", "Deck1955/y.md"],
        true,
        &["deck1955", "Mid1955", "Hall1955"],
        &["Other1955", "Target1955"],
    );
    let deck_id = dir_id(&session, "Deck1955");

    bind_one(&session, "Deck1955/Mid1955/Hall1955/x.md");

    let mut dirs = strings(&["Deck1955", "Other1955", "Other1955/Target1955"]);
    dirs.push("deck1955".to_string());
    dirs.push("deck1955/Mid1955".to_string());
    assert_eq!(index_paths(&session, "dirs"), dirs);
    assert_eq!(tree_dirs(&session), dirs);
    assert_eq!(
        tree_files(&session),
        strings(&["Deck1955/y.md", "Other1955/Target1955/x.md"])
    );

    bind_one(&session, "Deck1955/y.md");

    let bound = index_paths(&session, "dirs");
    assert_eq!(tree_dirs(&session), bound);
    assert_eq!(dir_id_if_any(&session, "deck1955"), Some(deck_id));
    assert_eq!(dirs_a_scan_gives(&session), bound);
}

/// Move the folder `folder` names to the folder `target` names, outside
/// Slate, and put a junction to it in its place.
#[cfg(windows)]
fn swap_for_a_junction(root: &std::path::Path, folder: &[&str], target: &[&str]) {
    let at = folder
        .iter()
        .fold(root.to_path_buf(), |path, part| path.join(part));
    let to = target
        .iter()
        .fold(root.to_path_buf(), |path, part| path.join(part));
    std::fs::create_dir_all(to.parent().unwrap()).unwrap();
    std::fs::rename(&at, &to).unwrap();
    std::fs::create_dir(&at).unwrap();
    crate::vault::test_support::junction(&at, &to);
}

/// 46-03 red team on the Codex round 5 fix, minor 1: below a folder whose
/// lookup failed, a junction is still unlisted, since its kind is read
/// before the stored-folder test. Its row, and the row of the folder below
/// it, go once no note stands under them, and nothing moves into the
/// junction's target. Before, the junction read as unknown, its row stayed,
/// and the folder below it, answered through the junction, moved its row
/// into the target.
#[cfg(windows)]
#[test]
fn a_junction_below_a_failed_folder_lookup_moves_no_row_into_its_target() {
    let (tmp, provider, session) = one_alias_vault_holding(
        "unused1955.md",
        "UNUSED1955.md",
        &[("Deck1955/Hall1955/Sub1955/x.md", "# x\n".as_bytes())],
    );
    // `Deck1955` became `deck1955` outside Slate, `Hall1955` moved to
    // `deck1955/Real1955`, and a junction to it took `Hall1955`'s name.
    let root = tmp.path();
    std::fs::rename(root.join("Deck1955"), root.join("deck1955")).unwrap();
    swap_for_a_junction(root, &["deck1955", "Hall1955"], &["deck1955", "Real1955"]);
    let stored = |path: &str| session.canonical_path(path).unwrap();
    assert_eq!(
        stored("Deck1955/Hall1955/Sub1955/x.md").as_deref(),
        Some("deck1955/Real1955/Sub1955/x.md")
    );
    let sub_id = dir_id(&session, "Deck1955/Hall1955/Sub1955");
    *provider.lookup_fails_for.lock().unwrap() = Some("Deck1955");

    bind_one(&session, "Deck1955/Hall1955/Sub1955/x.md");

    let files = strings(&["deck1955/Real1955/Sub1955/x.md"]);
    assert_eq!(index_paths(&session, "files"), files);
    let mut dirs = strings(&["Deck1955", "deck1955", "deck1955/Real1955"]);
    dirs.push("deck1955/Real1955/Sub1955".to_string());
    assert_eq!(index_paths(&session, "dirs"), dirs);
    assert_ne!(
        dir_id_if_any(&session, "deck1955/Real1955/Sub1955"),
        Some(sub_id)
    );
    assert_eq!(tree_files(&session), files);
}

/// 46-03 red team on the Codex round 5 fix, minor 2: below a folder whose
/// lookup failed, each folder is looked up, and one whose answer is the
/// stored path's folder at its depth moves from the spelling its rows
/// stand under, keeping its id, even where its name already matches the
/// stored one. The failed folder's row stays until a scan. Before Codex
/// round 5, a folder whose name matched was taken for no alias, with no
/// lookup, and its row stayed under the failed folder's spelling.
#[test]
fn a_folder_below_a_failed_folder_lookup_moves_where_its_name_already_matches() {
    let (_tmp, provider, session) = one_alias_vault_holding(
        "lid1955/Deep1955/Note.md",
        "Lid1955/Deep1955/Note.md",
        &[("lid1955/Deep1955/Note.md", "- [ ] one\n".as_bytes())],
    );
    index_under_old_folder_spelling(&session, "lid1955", "Lid1955");
    let deep_id = dir_id(&session, "Lid1955/Deep1955");
    plant_marker(&session, "Lid1955/Deep1955/Note.md", false);
    *provider.lookup_fails_for.lock().unwrap() = Some("Lid1955");

    session.note_tasks("Lid1955/Deep1955/Note.md", 50).unwrap();

    let files = strings(&["lid1955/Deep1955/Note.md"]);
    assert_eq!(index_paths(&session, "files"), files);
    assert_eq!(
        index_paths(&session, "dirs"),
        strings(&["Lid1955", "lid1955", "lid1955/Deep1955"])
    );
    assert_eq!(dir_id(&session, "lid1955/Deep1955"), deep_id);
    assert_eq!(tree_files(&session), files);
}

/// 46-03 red team on the Codex round 5 fix, minor 3: a folder of an alias
/// path whose answer has a component that starts with '.' is unlisted, even
/// in place under a dot folder the alias path shares with the stored path,
/// so no row is written at or under the dot folder, which no scan lists.
/// Such an alias needs a marker under a dot folder, which no save plants;
/// the fact plants it.
#[test]
fn an_alias_folder_under_a_dot_folder_gets_no_row() {
    let (_tmp, _provider, session) = one_alias_vault_holding(
        ".dot1955/hall1955/n.md",
        ".dot1955/Hall1955/n.md",
        &[(".dot1955/hall1955/n.md", "- [ ] one\n".as_bytes())],
    );
    plant_marker(&session, ".dot1955/Hall1955/n.md", false);

    let _ = session.tasks_in_vault(crate::TaskFilter::default(), Paging::first(50));

    // Without the dot test the walk would take `.dot1955/hall1955` for in
    // place and write its row, and `.dot1955`'s with it.
    let files = index_paths(&session, "files");
    assert!(
        !files.contains(&".dot1955/Hall1955/n.md".to_string()),
        "{files:?}"
    );
    let dirs = index_paths(&session, "dirs");
    assert!(
        !dirs.iter().any(|dir| dir.starts_with(".dot1955")),
        "{dirs:?}"
    );
}

/// 46-03 red team on the Codex round 5 fix, minor 3: a folder whose kind
/// cannot be read, by an error or by no answer, counts as a failed lookup.
/// Its rows stay for the next scan, the binding goes on, and the stored
/// folder gets its row, so the Files tree reaches the note.
#[test]
fn a_folder_whose_kind_cannot_be_read_keeps_its_rows() {
    for fails in [true, false] {
        let (_tmp, provider, session) = one_alias_vault_holding(
            "kind1955/Note.md",
            "Kind1955/Note.md",
            &[("kind1955/Note.md", "- [ ] one\n".as_bytes())],
        );
        index_under_old_folder_spelling(&session, "kind1955", "Kind1955");
        plant_marker(&session, "Kind1955/Note.md", false);
        *provider.kind_unread_for.lock().unwrap() = Some(("kind1955", fails));

        session.note_tasks("Kind1955/Note.md", 50).unwrap();

        let files = strings(&["kind1955/Note.md"]);
        assert_eq!(index_paths(&session, "files"), files, "fails {fails}");
        assert_eq!(
            index_paths(&session, "dirs"),
            strings(&["Kind1955", "kind1955"]),
            "fails {fails}"
        );
        assert_eq!(tree_files(&session), files, "fails {fails}");
    }
}

/// 46-03 red team on the Codex round 5 fix, minor 3: a link settles every
/// folder below it, so none is looked up. `Inner1955`, kept by `w.md`, and
/// `Deep1955`, emptied, are decided with no lookup; the only path below the
/// junction asked for is the bound note's own.
#[cfg(windows)]
#[test]
fn no_folder_below_a_junction_is_looked_up() {
    let (tmp, provider, session) = one_alias_vault_holding(
        "unused1955.md",
        "UNUSED1955.md",
        &[
            (
                "deck1955/Hall1955/Inner1955/Deep1955/x.md",
                "# x\n".as_bytes(),
            ),
            ("deck1955/Hall1955/Inner1955/w.md", "# w\n".as_bytes()),
        ],
    );
    swap_for_a_junction(
        tmp.path(),
        &["deck1955", "Hall1955"],
        &["Other1955", "Target1955"],
    );
    provider.looked_up.lock().unwrap().clear();
    let bound = "deck1955/Hall1955/Inner1955/Deep1955/x.md";

    bind_one(&session, bound);

    let below: Vec<String> = provider
        .looked_up
        .lock()
        .unwrap()
        .iter()
        .filter(|path| path.starts_with("deck1955/Hall1955/") && *path != bound)
        .cloned()
        .collect();
    assert_eq!(below, Vec::<String>::new());
    let dirs = index_paths(&session, "dirs");
    assert!(
        dirs.contains(&"deck1955/Hall1955/Inner1955".to_string()),
        "{dirs:?}"
    );
    assert!(
        !dirs.contains(&"deck1955/Hall1955/Inner1955/Deep1955".to_string()),
        "{dirs:?}"
    );
}

/// 46-03 red team round 1, fix 5: a scan's prune asks the volume for a
/// pruned row's stored spelling only when a link names the row. A row no
/// link names costs no lookup; a row under an alias that a link names
/// costs one.
#[test]
fn a_scans_prune_looks_up_only_the_rows_a_link_names() {
    let (tmp, provider, session) = one_alias_vault_holding(
        "named1955.md",
        "NAMED1955.md",
        &[
            ("named1955.md", "# named\n".as_bytes()),
            ("New.md", "[[NAMED1955]]\n".as_bytes()),
            ("plain1955.md", "# plain\n".as_bytes()),
        ],
    );
    let lookups = || provider.lookups.load(std::sync::atomic::Ordering::SeqCst);

    std::fs::remove_file(tmp.path().join("plain1955.md")).unwrap();
    let before = lookups();
    session.scan_initial(&CancelToken::new()).unwrap();
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["New.md", "named1955.md"])
    );
    assert_eq!(lookups(), before, "no link names the pruned row");

    plant_alias_row(&session, "named1955.md", "NAMED1955.md");
    point_link_at(&session, "NAMED1955", "NAMED1955.md");
    let before = lookups();
    session.scan_initial(&CancelToken::new()).unwrap();
    assert_eq!(
        index_paths(&session, "files"),
        strings(&["New.md", "named1955.md"])
    );
    assert_eq!(lookups(), before + 1, "a link names the pruned alias row");
}
