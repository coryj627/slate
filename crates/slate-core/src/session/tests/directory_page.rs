// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! W1-RT-14 goldens for the bounded, dirs-first directory page contract.

use std::path::Path;

use super::super::directory_page::{
    DirectoryPageTestPhase, directory_query, file_query, install_directory_page_test_hook,
};
use super::common::*;
use super::*;

fn mkdir(root: &Path, relative: &str) {
    std::fs::create_dir_all(root.join(relative)).unwrap();
}

fn page_names(page: &DirListingPage) -> Vec<String> {
    page.dirs
        .iter()
        .map(|dir| format!("d:{}", dir.name))
        .chain(page.files.iter().map(|file| format!("f:{}", file.name)))
        .collect()
}

#[test]
fn directory_only_overflow_is_bounded_and_keyset_paged() {
    let (tmp, session) = make_vault(|_| {});
    for name in ["Zulu", "alpha", "Echo", "bravo", "delta"] {
        mkdir(tmp.path(), name);
    }
    session.scan_initial(&CancelToken::new()).unwrap();

    let cancel = CancelToken::new();
    let first = session
        .list_dir_children_page("", Paging::first(2), &cancel)
        .unwrap();
    assert_eq!(page_names(&first), ["d:alpha", "d:bravo"]);
    assert!(first.truncated);
    let snapshot = first.snapshot_id.clone();

    let second = session
        .list_dir_children_page("", Paging::after(first.next_cursor.unwrap(), 2), &cancel)
        .unwrap();
    assert_eq!(page_names(&second), ["d:delta", "d:Echo"]);
    assert!(second.truncated);
    assert_eq!(second.snapshot_id, snapshot);

    let third = session
        .list_dir_children_page("", Paging::after(second.next_cursor.unwrap(), 2), &cancel)
        .unwrap();
    assert_eq!(page_names(&third), ["d:Zulu"]);
    assert!(!third.truncated);
    assert!(third.next_cursor.is_none());
    assert_eq!(third.snapshot_id, snapshot);
}

#[test]
fn mixed_page_crosses_the_dirs_first_boundary_without_order_drift() {
    let (tmp, session) = make_vault(|provider| {
        for name in ["Zulu.md", "alpha.md", "bravo.md"] {
            provider.write_file(name, b"# note\n").unwrap();
        }
    });
    mkdir(tmp.path(), "Zulu");
    mkdir(tmp.path(), "beta");
    session.scan_initial(&CancelToken::new()).unwrap();

    let cancel = CancelToken::new();
    let first = session
        .list_dir_children_page("", Paging::first(3), &cancel)
        .unwrap();
    assert_eq!(page_names(&first), ["d:beta", "d:Zulu", "f:alpha.md"]);
    assert!(first.truncated);

    let second = session
        .list_dir_children_page("", Paging::after(first.next_cursor.unwrap(), 3), &cancel)
        .unwrap();
    assert_eq!(page_names(&second), ["f:bravo.md", "f:Zulu.md"]);
    assert!(!second.truncated);
}

#[test]
fn page_local_directory_summaries_keep_counts_and_folder_note_semantics() {
    let (tmp, session) = make_vault(|provider| {
        provider
            .write_file("alpha/alpha.md", b"# folder note\n")
            .unwrap();
        provider.write_file("alpha/child.md", b"# child\n").unwrap();
        provider
            .write_file("alpha/nested/deep.md", b"# deep\n")
            .unwrap();
        provider.write_file("zulu/only.md", b"# only\n").unwrap();
    });
    mkdir(tmp.path(), "alpha/empty");
    session.scan_initial(&CancelToken::new()).unwrap();

    let page = session
        .list_dir_children_page("", Paging::first(1), &CancelToken::new())
        .unwrap();
    let [alpha] = page.dirs.as_slice() else {
        panic!("expected exactly one bounded directory row");
    };
    assert_eq!(alpha.name, "alpha");
    assert_eq!(alpha.child_dir_count, 2);
    assert_eq!(alpha.child_file_count, 2);
    assert!(alpha.has_folder_note);
    assert!(page.truncated);
}

#[test]
fn mutation_between_pages_fails_closed_for_same_and_other_connections() {
    let (tmp, session) = make_vault(|_| {});
    for name in ["alpha", "beta", "gamma"] {
        mkdir(tmp.path(), name);
    }
    session.scan_initial(&CancelToken::new()).unwrap();
    let cancel = CancelToken::new();

    let first = session
        .list_dir_children_page("", Paging::first(1), &cancel)
        .unwrap();
    session.create_folder("delta").unwrap();
    let same_session =
        session.list_dir_children_page("", Paging::after(first.next_cursor.unwrap(), 1), &cancel);
    assert!(matches!(
        same_session,
        Err(VaultError::InvalidArgument { message }) if message.contains("stale")
    ));

    let restarted = session
        .list_dir_children_page("", Paging::first(1), &cancel)
        .unwrap();
    let other = VaultSession::from_filesystem(tmp.path().to_path_buf()).unwrap();
    other.create_folder("epsilon").unwrap();
    let other_connection = session.list_dir_children_page(
        "",
        Paging::after(restarted.next_cursor.unwrap(), 1),
        &cancel,
    );
    assert!(matches!(
        other_connection,
        Err(VaultError::InvalidArgument { message }) if message.contains("stale")
    ));
}

#[test]
fn cursor_parent_limit_and_cancellation_fail_closed() {
    let (tmp, session) = make_vault(|_| {});
    mkdir(tmp.path(), "alpha/child");
    mkdir(tmp.path(), "beta");
    session.scan_initial(&CancelToken::new()).unwrap();

    let cancel = CancelToken::new();
    let first = session
        .list_dir_children_page("", Paging::first(1), &cancel)
        .unwrap();
    assert!(matches!(
        session.list_dir_children_page(
            "alpha",
            Paging::after(first.next_cursor.unwrap(), 1),
            &cancel,
        ),
        Err(VaultError::InvalidArgument { message })
            if message.contains("different parent")
    ));
    assert!(matches!(
        session.list_dir_children_page("", Paging::first(0), &cancel),
        Err(VaultError::InvalidArgument { .. })
    ));
    assert!(matches!(
        session.list_dir_children_page("", Paging::first(10_001), &cancel),
        Err(VaultError::InvalidArgument { .. })
    ));

    let cancelled = CancelToken::new();
    cancelled.cancel();
    assert!(matches!(
        session.list_dir_children_page("", Paging::first(1), &cancelled),
        Err(VaultError::Cancelled)
    ));

    for malformed in ["not-a-cursor".to_string(), "x".repeat(300_000)] {
        assert!(matches!(
            session.list_dir_children_page("", Paging::after(malformed, 1), &CancelToken::new(),),
            Err(VaultError::InvalidArgument { .. })
        ));
    }
}

#[test]
fn files_only_pages_seek_past_directories_and_scope_bind_the_cursor() {
    let (tmp, session) = make_vault(|provider| {
        for name in ["alpha.md", "beta.md", "gamma.md"] {
            provider.write_file(name, b"# note\n").unwrap();
        }
    });
    for name in ["a-dir", "b-dir", "c-dir"] {
        mkdir(tmp.path(), name);
    }
    session.scan_initial(&CancelToken::new()).unwrap();

    let first = session
        .list_dir_files_page("", Paging::first(2), &CancelToken::new())
        .unwrap();
    assert!(first.dirs.is_empty());
    assert_eq!(
        first
            .files
            .iter()
            .map(|file| file.name.as_str())
            .collect::<Vec<_>>(),
        ["alpha.md", "beta.md"]
    );
    let cursor = first.next_cursor.unwrap();
    assert!(matches!(
        session.list_dir_children_page(
            "",
            Paging::after(cursor.clone(), 2),
            &CancelToken::new(),
        ),
        Err(VaultError::InvalidArgument { message }) if message.contains("scope")
    ));
    let second = session
        .list_dir_files_page("", Paging::after(cursor, 2), &CancelToken::new())
        .unwrap();
    assert_eq!(second.files.len(), 1);
    assert!(!second.truncated);
}

#[test]
fn cursor_is_session_bound_even_when_the_database_snapshot_matches() {
    let (tmp, first_session) = make_vault(|_| {});
    for name in ["alpha", "beta"] {
        mkdir(tmp.path(), name);
    }
    first_session.scan_initial(&CancelToken::new()).unwrap();
    let first = first_session
        .list_dir_children_page("", Paging::first(1), &CancelToken::new())
        .unwrap();
    let other_session = VaultSession::from_filesystem(tmp.path().to_path_buf()).unwrap();
    assert!(matches!(
        other_session.list_dir_children_page(
            "",
            Paging::after(first.next_cursor.unwrap(), 1),
            &CancelToken::new(),
        ),
        Err(VaultError::InvalidArgument { message }) if message.contains("session")
    ));
}

#[test]
fn equal_unicode_sort_keys_continue_by_binary_path_without_loss() {
    let (_tmp, session) = make_vault(|_| {});
    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "INSERT INTO dirs (path, parent_path, name) VALUES ('a-path', '', ?1)",
            ["E\u{0301}TUDE"],
        )
        .unwrap();
        conn.execute(
            "INSERT INTO dirs (path, parent_path, name) VALUES ('z-path', '', ?1)",
            ["ÉTUDE"],
        )
        .unwrap();
    }
    let first = session
        .list_dir_children_page("", Paging::first(1), &CancelToken::new())
        .unwrap();
    assert_eq!(first.dirs[0].path, "a-path");
    let second = session
        .list_dir_children_page(
            "",
            Paging::after(first.next_cursor.unwrap(), 1),
            &CancelToken::new(),
        )
        .unwrap();
    assert_eq!(second.dirs[0].path, "z-path");
}

/// Plan 47 CB-45c (design §6): another connection commits while a page's
/// statements run on the read connection. The page answers whole, from the
/// snapshot its read transaction began with, and the next page, whose
/// cursor names that snapshot, is refused as stale.
#[test]
fn an_external_commit_during_a_page_leaves_the_page_whole_and_refuses_the_next() {
    let (_tmp, session, page) = page_with_an_external_commit_inside(false);

    let page = page.expect("the page answers its own snapshot whole");
    assert_eq!(page_names(&page), ["d:beta"]);
    let next = session.list_dir_children_page(
        "race",
        Paging::after(page.next_cursor.expect("gamma is left"), 1),
        &CancelToken::new(),
    );
    assert!(
        matches!(
            &next,
            Err(VaultError::InvalidArgument { message }) if message.contains("stale")
        ),
        "{next:?}"
    );
}

/// The partner (CB-45c, design §6): with the read connection disabled, the
/// page runs on the session's connection, outside any read transaction,
/// and a commit inside it fails the whole page, as before.
#[test]
fn in_flight_external_commit_fails_the_whole_page_on_the_sessions_connection() {
    let (_tmp, _session, page) = page_with_an_external_commit_inside(true);

    assert!(
        matches!(
            &page,
            Err(VaultError::InvalidArgument { message }) if message.contains("stale")
        ),
        "{page:?}"
    );
}

/// #2012 (its restart half): with the read connection disabled, a first
/// page runs on the session's connection outside any read transaction, and
/// another session commits inside it. A first page carries no cursor, so
/// its caller has nothing to restart from: the page restarts itself and
/// answers whole from the index the commit left.
#[test]
fn a_first_page_another_session_commits_inside_restarts_on_the_sessions_connection() {
    let (tmp, session) = make_vault(|_| {});
    for name in ["restart/alpha", "restart/beta", "restart/gamma"] {
        mkdir(tmp.path(), name);
    }
    session.scan_initial(&CancelToken::new()).unwrap();
    session.disable_read_connection_for_tests();
    let root = tmp.path().to_path_buf();
    install_directory_page_test_hook(
        "restart".into(),
        DirectoryPageTestPhase::AfterDirectoryQuery,
        std::sync::Arc::new(move || {
            let root = root.clone();
            // Another session, on its own thread, so its write never waits
            // for a connection this thread holds.
            std::thread::spawn(move || {
                let other = VaultSession::from_filesystem(root).unwrap();
                other.create_folder("restart/delta").unwrap();
            })
            .join()
            .unwrap();
        }),
    );

    let page = session.list_dir_children_page("restart", Paging::first(10), &CancelToken::new());

    let page = page.expect("the first page restarted and answered");
    assert_eq!(
        page_names(&page),
        ["d:alpha", "d:beta", "d:delta", "d:gamma"]
    );
    assert!(!page.truncated);
}

/// #2012, its restart half (red team round 1, finding 3): with the read
/// connection disabled, another session commits inside every attempt of a
/// first page. The page gives up after its first attempt and three
/// restarts with the stale refusal; it does not loop.
#[test]
fn a_first_page_another_session_commits_inside_every_time_gives_up_after_its_restarts() {
    let (tmp, session) = make_vault(|_| {});
    for name in ["restart-bound/alpha", "restart-bound/beta"] {
        mkdir(tmp.path(), name);
    }
    session.scan_initial(&CancelToken::new()).unwrap();
    session.disable_read_connection_for_tests();
    let attempts = std::sync::Arc::new(std::sync::atomic::AtomicU32::new(0));
    commit_inside_every_attempt(tmp.path().to_path_buf(), attempts.clone());

    let page =
        session.list_dir_children_page("restart-bound", Paging::first(10), &CancelToken::new());

    assert!(
        matches!(
            &page,
            Err(VaultError::InvalidArgument { message }) if message.contains("stale")
        ),
        "{page:?}"
    );
    assert_eq!(
        attempts.load(std::sync::atomic::Ordering::SeqCst),
        4,
        "the first attempt and its three restarts"
    );
}

/// How many attempts [`commit_inside_every_attempt`] races before its hook
/// stops committing. It lies past the page's bound, so a page that never
/// gives up answers whole once the commits stop, and fails its fact
/// instead of looping.
const RACED_ATTEMPTS_CAP: u32 = 10;

/// Installs a hook for the next attempt of a page under `restart-bound`:
/// another session, on its own thread, creates a folder there after the
/// page's directory query, and the hook installs itself again for the
/// attempt after, up to [`RACED_ATTEMPTS_CAP`]. The seam removes a hook
/// before it runs it, so each attempt meets one. The hook a page leaves
/// unfired keys on `restart-bound`, which no other fact uses.
fn commit_inside_every_attempt(
    root: std::path::PathBuf,
    attempts: std::sync::Arc<std::sync::atomic::AtomicU32>,
) {
    install_directory_page_test_hook(
        "restart-bound".into(),
        DirectoryPageTestPhase::AfterDirectoryQuery,
        std::sync::Arc::new(move || {
            let attempt = attempts.fetch_add(1, std::sync::atomic::Ordering::SeqCst) + 1;
            let writer_root = root.clone();
            std::thread::spawn(move || {
                let other = VaultSession::from_filesystem(writer_root).unwrap();
                other
                    .create_folder(&format!("restart-bound/extra-{attempt}"))
                    .unwrap();
            })
            .join()
            .unwrap();
            if attempt < RACED_ATTEMPTS_CAP {
                commit_inside_every_attempt(root.clone(), attempts.clone());
            }
        }),
    );
}

/// `race/alpha`, `race/beta` and `race/gamma`, the first page of one, and
/// the second page, during which another session creates `race/delta`
/// (after the page's directory query); with `on_main`, the session has no
/// read connection from before the first page.
fn page_with_an_external_commit_inside(
    on_main: bool,
) -> (
    tempfile::TempDir,
    VaultSession,
    Result<DirListingPage, VaultError>,
) {
    let (tmp, session) = make_vault(|_| {});
    for name in ["race/alpha", "race/beta", "race/gamma"] {
        mkdir(tmp.path(), name);
    }
    session.scan_initial(&CancelToken::new()).unwrap();
    if on_main {
        session.disable_read_connection_for_tests();
    }
    let first = session
        .list_dir_children_page("race", Paging::first(1), &CancelToken::new())
        .unwrap();

    let (entered_tx, entered_rx) = std::sync::mpsc::channel();
    let (committed_tx, committed_rx) = std::sync::mpsc::channel();
    let committed_rx = std::sync::Arc::new(std::sync::Mutex::new(committed_rx));
    let hook_committed_rx = committed_rx.clone();
    install_directory_page_test_hook(
        "race".into(),
        DirectoryPageTestPhase::AfterDirectoryQuery,
        std::sync::Arc::new(move || {
            entered_tx.send(()).expect("signal query admission");
            hook_committed_rx
                .lock()
                .unwrap()
                .recv_timeout(std::time::Duration::from_secs(10))
                .expect("external writer did not finish");
        }),
    );
    let root = tmp.path().to_path_buf();
    let writer = std::thread::spawn(move || {
        let outcome = (|| {
            entered_rx
                .recv_timeout(std::time::Duration::from_secs(10))
                .expect("directory query did not reach the hook");
            let other = VaultSession::from_filesystem(root)?;
            other.create_folder("race/delta")
        })();
        // Never strand the query hook if opening or writing fails.
        let _ = committed_tx.send(());
        outcome
    });

    let result = session.list_dir_children_page(
        "race",
        Paging::after(first.next_cursor.unwrap(), 1),
        &CancelToken::new(),
    );
    writer.join().unwrap().unwrap();
    (tmp, session, result)
}

#[test]
fn cancellation_after_admission_interrupts_sqlite_work() {
    let (tmp, session) = make_vault(|_| {});
    mkdir(tmp.path(), "cancel/alpha");
    for index in 0..2_000 {
        mkdir(tmp.path(), &format!("cancel/alpha/child-{index:04}"));
    }
    session.scan_initial(&CancelToken::new()).unwrap();
    let cancel = CancelToken::new();
    let hook_cancel = cancel.clone();
    install_directory_page_test_hook(
        "cancel".into(),
        DirectoryPageTestPhase::BeforeDirectoryQuery,
        std::sync::Arc::new(move || hook_cancel.cancel()),
    );
    assert!(matches!(
        session.list_dir_children_page("cancel", Paging::first(1), &cancel),
        Err(VaultError::Cancelled)
    ));
}

#[test]
fn continuation_queries_range_seek_the_parent_tree_indexes() {
    let (_tmp, session) = make_vault(|_| {});
    let conn = session.conn.lock().unwrap();
    let explain = |query: String| -> Vec<String> {
        let mut stmt = conn
            .prepare(&format!("EXPLAIN QUERY PLAN {query}"))
            .unwrap();
        stmt.query_map(rusqlite::params!["", "middle", "middle", 20_i64], |row| {
            row.get::<_, String>(3)
        })
        .unwrap()
        .map(Result::unwrap)
        .collect()
    };
    let directory_plan = explain(directory_query(true));
    assert!(
        directory_plan
            .iter()
            .any(|detail| detail.contains("idx_dirs_parent_tree") && detail.contains(">?")),
        "directory continuation must be a range seek: {directory_plan:?}"
    );
    let file_plan = explain(file_query(true));
    assert!(
        file_plan
            .iter()
            .any(|detail| detail.contains("idx_files_parent_tree") && detail.contains(">?")),
        "file continuation must be a range seek: {file_plan:?}"
    );
}

#[test]
fn bounded_page_indexes_are_present() {
    let (_tmp, session) = make_vault(|_| {});
    let conn = session.conn.lock().unwrap();
    let mut stmt = conn
        .prepare("SELECT name FROM sqlite_master WHERE type = 'index'")
        .unwrap();
    let indexes: std::collections::HashSet<String> = stmt
        .query_map([], |row| row.get(0))
        .unwrap()
        .map(Result::unwrap)
        .collect();
    assert!(indexes.contains("idx_dirs_parent_tree"));
    assert!(indexes.contains("idx_files_parent_tree"));
}

/// #1900, the migration's route: migrations 026, 034 and 038 set
/// `size_bytes = -1` on every row, to force the scanner's slow path, and
/// leave the times alone. A file the next scan cannot read keeps that row,
/// with no quarantine involved, and it used to fail its folder's listing.
/// It lists with size 0 and the modified time it had.
#[test]
fn a_file_the_scan_after_a_migration_cannot_read_still_lists() {
    const UNREAD: &str = "notes/unread-after-upgrade.md";
    const READ: &str = "notes/read-after-upgrade.md";
    let body = b"---\nkind: probe\n---\nbody\n";
    let (_tmp, provider, session) = make_vault_with_deniable_reads(|p| {
        p.write_file(UNREAD, body).unwrap();
        p.write_file(READ, body).unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let before = session.get_file_summary(UNREAD).unwrap().unwrap();
    assert!(before.mtime_ms > 0, "premise: a real modified time");

    // What each of the three migrations does to the whole table.
    session
        .conn
        .lock()
        .unwrap()
        .execute("UPDATE files SET size_bytes = -1", [])
        .unwrap();
    provider.deny(UNREAD);
    let report = session
        .rescan_with_progress(&CancelToken::new(), None)
        .unwrap();
    assert_eq!(report.error_count, 1, "premise: the scan could not read it");

    let listed = assert_a_sentinel_size_lists_as_zero(&session, "notes", UNREAD, READ);
    assert_eq!(
        listed.mtime_ms, before.mtime_ms,
        "a migration leaves the row's times alone"
    );
    assert_eq!(
        session.get_file_summary(READ).unwrap().unwrap().size_bytes,
        body.len() as u64,
        "the scan healed the row it could read"
    );

    // The file reads again: the next scan heals its row too.
    provider.allow(UNREAD);
    let report = session
        .rescan_with_progress(&CancelToken::new(), None)
        .unwrap();
    assert_eq!(report.error_count, 0);
    assert_eq!(
        session
            .get_file_summary(UNREAD)
            .unwrap()
            .unwrap()
            .size_bytes,
        body.len() as u64
    );
}
