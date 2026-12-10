// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Plan 47 CB-45c (#1718, CB-45's design, phase 2): the Files tree's
//! directory pages, the file inventory and summary, and the tag tree read
//! through the session's read connection, so they do not wait behind a scan
//! that holds the session's connection.
//!
//! Every fact that parks a scan, holds the session's connection or holds the
//! read seat does it on its own thread or in a scope that releases it on
//! every way out, and reads on another thread under a deadline, so a read
//! that waits for a held connection fails at its deadline instead of hanging
//! the run.

use super::common::make_vault;
use super::*;
use crate::session::directory_page::{DirectoryPageTestPhase, install_directory_page_test_hook};
use crate::session::read_seat::{Fallback, read_seat_test_hook};
use std::cell::Cell;
use std::path::Path;
use std::sync::mpsc;
use std::time::{Duration, Instant};

/// How long a read may take while a scan holds the session's connection. An
/// idle read of these vaults takes a few milliseconds (CB-45c's step 0: 2 to
/// 18 ms on 1,000 notes, the read connection's first open included).
const ANSWER_DEADLINE: Duration = Duration::from_millis(1_000);

/// One step past the read seat's one-second spacing.
const PAST_THE_SPACING: Duration = Duration::from_millis(1_001);

/// How long a fact holds the read seat: past the seat's 250 ms bound.
const SEAT_HOLD: Duration = Duration::from_millis(400);

fn note(index: usize, tags: &str) -> String {
    format!("# Note {index}\n\nBody of note {index} {tags}\n")
}

/// Writes `text` at `relative` under `root`, making its folder.
fn write(root: &Path, relative: &str, text: &str) {
    let path = root.join(relative);
    std::fs::create_dir_all(path.parent().unwrap()).unwrap();
    std::fs::write(path, text).unwrap();
}

/// A vault of the files `fill` writes, scanned once.
fn scanned(fill: impl FnOnce(&Path)) -> (tempfile::TempDir, VaultSession) {
    let (tmp, session) = make_vault(|_| {});
    fill(tmp.path());
    session.scan_initial(&CancelToken::new()).unwrap();
    (tmp, session)
}

/// Fifty notes: `f/n00.md` to `f/n39.md` tagged `#keep`, `gone/g0.md` to
/// `gone/g4.md` tagged `#gonetag`, and five root notes; scanned.
fn tree_vault() -> (tempfile::TempDir, VaultSession) {
    scanned(|root| {
        for index in 0..40 {
            write(root, &format!("f/n{index:02}.md"), &note(index, "#keep"));
        }
        for index in 0..5 {
            write(root, &format!("gone/g{index}.md"), &note(index, "#gonetag"));
        }
        for name in ["a", "b", "c", "d", "e"] {
            write(root, &format!("{name}.md"), &note(0, "#root"));
        }
    })
}

/// Outside Slate: `f/n00.md` removed, `f/n01.md` renamed `f/renamed01.md`,
/// `gone/` and its tag removed, `new/x.md` added with `#fresh`.
fn change_outside(root: &Path) {
    std::fs::remove_file(root.join("f/n00.md")).unwrap();
    std::fs::rename(root.join("f/n01.md"), root.join("f/renamed01.md")).unwrap();
    std::fs::remove_dir_all(root.join("gone")).unwrap();
    std::fs::create_dir_all(root.join("new")).unwrap();
    std::fs::write(root.join("new/x.md"), note(99, "#fresh")).unwrap();
}

/// What a read issued while a rescan was parked answered.
struct Behind<T> {
    /// Whether the read answered before the deadline, with the park held.
    answered_while_parked: bool,
    /// The read's answer, whenever it came.
    answer: T,
    /// What the read seat logged from the read's start to the scan's end.
    log: Vec<ReadEvent>,
}

/// Parks a rescan of `session` at its first `point` (the scan's thread holds
/// the session's connection there), issues `read` on another thread, waits
/// for it up to [`ANSWER_DEADLINE`] with the park held, then releases the
/// park on every way out and collects the answer.
fn read_behind_a_park<T: Send>(
    session: &VaultSession,
    point: &'static str,
    read: impl Fn(&VaultSession) -> T + Send + Sync,
) -> Behind<T> {
    let (parked_tx, parked_rx) = mpsc::channel::<()>();
    let (release_tx, release_rx) = mpsc::channel::<()>();
    let (answer_tx, answer_rx) = mpsc::channel();
    session.take_read_log_for_tests();
    let read = &read;
    std::thread::scope(|scope| {
        let scan = scope.spawn(move || {
            let fired = Cell::new(false);
            scan_point_test_hook::install(Box::new(move |at| {
                if at == point && !fired.replace(true) {
                    let _ = parked_tx.send(());
                    // Released when the fact drops its sender, or after 30 s.
                    let _ = release_rx.recv_timeout(Duration::from_secs(30));
                }
            }));
            let report = session.rescan_with_progress(&CancelToken::new(), None);
            scan_point_test_hook::clear();
            report
        });
        let release = release_tx;
        parked_rx
            .recv_timeout(Duration::from_secs(30))
            .expect("the rescan reached its point");
        scope.spawn(move || {
            let _ = answer_tx.send(read(session));
        });
        let while_parked = answer_rx.recv_timeout(ANSWER_DEADLINE).ok();
        drop(release);
        let answered_while_parked = while_parked.is_some();
        let answer = match while_parked {
            Some(answer) => answer,
            None => answer_rx
                .recv_timeout(Duration::from_secs(60))
                .expect("the read answered once the park was released"),
        };
        scan.join().unwrap().expect("the rescan");
        Behind {
            answered_while_parked,
            answer,
            log: session.take_read_log_for_tests(),
        }
    })
}

fn served_by_the_read_connection(log: &[ReadEvent]) -> bool {
    log.iter()
        .any(|event| matches!(event, ReadEvent::ServedByReader { .. }))
        && !log
            .iter()
            .any(|event| matches!(event, ReadEvent::ServedByMain(_)))
}

/// Asserts what facts 1 to 10 assert of one read behind a park at `point`.
fn assert_answered_behind_the_park<T: std::fmt::Debug>(
    name: &str,
    point: &str,
    behind: &Behind<T>,
    expected: bool,
    describe: impl Fn(&T) -> bool,
) {
    assert!(
        behind.answered_while_parked,
        "{name} did not answer within {ANSWER_DEADLINE:?} while the scan, parked at {point:?}, held the session's connection"
    );
    assert!(
        served_by_the_read_connection(&behind.log),
        "{name} was not served by the read connection: {:?}",
        behind.log
    );
    assert_eq!(
        describe(&behind.answer),
        expected,
        "{name} at {point:?}: {:?}",
        behind.answer
    );
}

fn first_page(limit: u32) -> Paging {
    Paging::first(limit)
}

/// The nine moved reads, each with what it answers before the scan (`true`)
/// and after it (`false`) on [`tree_vault`] changed by [`change_outside`].
type Probe = (&'static str, fn(&VaultSession) -> bool);

fn moved_reads() -> [Probe; 9] {
    [
        ("list_dir_children_page", |s| {
            let page = s
                .list_dir_children_page("", first_page(100), &CancelToken::new())
                .unwrap();
            page.dirs.iter().any(|dir| dir.path == "gone")
        }),
        ("list_dir_files_page", |s| {
            let page = s
                .list_dir_files_page("f", first_page(100), &CancelToken::new())
                .unwrap();
            page.files.iter().any(|file| file.path == "f/n00.md")
        }),
        ("list_dir_children", |s| {
            let listing = s.list_dir_children("f", first_page(100)).unwrap();
            listing
                .files
                .items
                .iter()
                .any(|file| file.path == "f/n00.md")
        }),
        ("list_files", |s| {
            let page = s
                .list_files(FileFilter::All, first_page(100), &CancelToken::new())
                .unwrap();
            page.items.iter().any(|file| file.path == "gone/g0.md")
        }),
        ("get_file_summary", |s| {
            s.get_file_summary("f/n00.md").unwrap().is_some()
        }),
        ("tag_tree_page", |s| {
            let page = s
                .tag_tree_page(first_page(100), &CancelToken::new())
                .unwrap();
            page.entries.iter().any(|entry| entry.full == "gonetag")
        }),
        ("tag_tree", |s| {
            let tree = s.tag_tree().unwrap();
            tree.roots.iter().any(|root| root.full == "gonetag")
        }),
        ("list_tags", |s| {
            s.list_tags().unwrap().iter().any(|tag| tag == "gonetag")
        }),
        ("tags_for_files", |s| {
            let counts = s.tags_for_files(vec!["gone/g0.md".to_owned()]).unwrap();
            counts.iter().any(|count| count.tag == "gonetag")
        }),
    ]
}

fn read_answers_while_a_scan_holds_the_writer(index: usize) {
    let (name, read) = moved_reads()[index];
    let (tmp, session) = tree_vault();
    change_outside(tmp.path());
    let behind = read_behind_a_park(&session, "file", read);
    assert_answered_behind_the_park(name, "file", &behind, true, |answer| *answer);
    assert!(
        !read(&session),
        "{name}: the scan's result once it committed"
    );
}

/// CB-45c fact 1.
#[test]
fn list_dir_children_page_answers_while_a_scan_holds_the_writer() {
    read_answers_while_a_scan_holds_the_writer(0);
}

/// CB-45c fact 2.
#[test]
fn list_dir_files_page_answers_while_a_scan_holds_the_writer() {
    read_answers_while_a_scan_holds_the_writer(1);
}

/// CB-45c fact 3.
#[test]
fn list_dir_children_answers_while_a_scan_holds_the_writer() {
    read_answers_while_a_scan_holds_the_writer(2);
}

/// CB-45c fact 4.
#[test]
fn list_files_answers_while_a_scan_holds_the_writer() {
    read_answers_while_a_scan_holds_the_writer(3);
}

/// CB-45c fact 5.
#[test]
fn get_file_summary_answers_while_a_scan_holds_the_writer() {
    read_answers_while_a_scan_holds_the_writer(4);
}

/// CB-45c fact 6.
#[test]
fn tag_tree_page_answers_while_a_scan_holds_the_writer() {
    read_answers_while_a_scan_holds_the_writer(5);
}

/// CB-45c fact 7.
#[test]
fn tag_tree_answers_while_a_scan_holds_the_writer() {
    read_answers_while_a_scan_holds_the_writer(6);
}

/// CB-45c fact 8.
#[test]
fn list_tags_answers_while_a_scan_holds_the_writer() {
    read_answers_while_a_scan_holds_the_writer(7);
}

/// CB-45c fact 9.
#[test]
fn tags_for_files_answers_while_a_scan_holds_the_writer() {
    read_answers_while_a_scan_holds_the_writer(8);
}

/// CB-45c fact 10: the nine reads, issued after the scan's commit while its
/// maintenance still holds the session's connection, answer the scan's
/// result from the read connection.
#[test]
fn the_moved_reads_after_a_scans_commit_see_its_result_while_it_holds_the_writer() {
    for (name, read) in moved_reads() {
        let (tmp, session) = tree_vault();
        change_outside(tmp.path());
        let behind = read_behind_a_park(&session, "maintenance", read);
        assert_answered_behind_the_park(name, "maintenance", &behind, false, |answer| *answer);
    }
}

/// CB-45c fact 11 (step 0d): copying a wikilink while a scan adds a
/// namesake waits for the scan and names the note it was copied for; it
/// never reads the read connection.
#[test]
fn copying_a_wikilink_during_a_scan_names_the_note_it_was_copied_for() {
    let (tmp, session) = scanned(|root| write(root, "Z/Target.md", "# Target\n"));
    write(tmp.path(), "A/Target.md", "# Target\n");

    let behind = read_behind_a_park(&session, "file", |s| s.wikilink_for_path("Z/Target.md"));

    assert!(
        !behind.answered_while_parked,
        "the copy answered while the scan held the session's connection"
    );
    assert_eq!(
        behind.answer.unwrap().as_deref(),
        Some("[[Z/Target]]"),
        "the link names the note it was copied for once the scan committed"
    );
    assert!(
        !behind
            .log
            .iter()
            .any(|event| matches!(event, ReadEvent::ServedByReader { .. })),
        "the copy read the read connection: {:?}",
        behind.log
    );
}

/// CB-45c fact 12 (the spec's §2): a page's rows come from the snapshot its
/// cursor names. A commit on another connection after the page's snapshot is
/// captured and before its first query does not reach the page's rows, the
/// page answers whole, and its continuation is refused because the index
/// moved.
#[test]
fn a_page_names_the_snapshot_its_rows_came_from() {
    let (tmp, session) = make_vault(|_| {});
    for name in ["snap/alpha", "snap/beta", "snap/gamma"] {
        std::fs::create_dir_all(tmp.path().join(name)).unwrap();
    }
    session.scan_initial(&CancelToken::new()).unwrap();
    let root = tmp.path().to_path_buf();
    install_directory_page_test_hook(
        "snap".into(),
        DirectoryPageTestPhase::BeforeDirectoryQuery,
        std::sync::Arc::new(move || {
            let root = root.clone();
            // Another session, on its own thread, so its write never waits
            // for a connection this thread holds.
            std::thread::spawn(move || {
                let other = VaultSession::from_filesystem(root).unwrap();
                other.create_folder("snap/aardvark").unwrap();
            })
            .join()
            .unwrap();
        }),
    );

    let first = session.list_dir_children_page("snap", Paging::first(2), &CancelToken::new());

    let first = first.expect("the page answers whole from its own snapshot");
    let names: Vec<_> = first.dirs.iter().map(|dir| dir.path.as_str()).collect();
    assert_eq!(
        names,
        ["snap/alpha", "snap/beta"],
        "the rows are the snapshot's, without the folder committed after it"
    );
    let next = session.list_dir_children_page(
        "snap",
        Paging::after(first.next_cursor.unwrap(), 2),
        &CancelToken::new(),
    );
    assert!(
        matches!(&next, Err(VaultError::InvalidArgument { message }) if message.contains("stale")),
        "the index moved under the cursor: {next:?}"
    );
}

/// Ten tags, one note each.
fn tag_vault() -> (tempfile::TempDir, VaultSession) {
    scanned(|root| {
        for index in 0..10 {
            write(
                root,
                &format!("t{index}.md"),
                &note(index, &format!("#tag{index}")),
            );
        }
    })
}

fn tag_page(
    session: &VaultSession,
    cursor: Option<String>,
) -> Result<crate::TagTreePage, VaultError> {
    session.tag_tree_page(Paging { cursor, limit: 2 }, &CancelToken::new())
}

fn is_stale(result: &Result<crate::TagTreePage, VaultError>) -> bool {
    matches!(result, Err(VaultError::InvalidArgument { message }) if message.contains("stale"))
}

/// Retires the read connection's current open through a failed rank, and
/// moves the clock past the spacing, so the next read opens it again.
fn force_a_reopen(session: &VaultSession) {
    read_seat_test_hook::install(Box::new(|point| {
        (point == read_seat_test_hook::Point::Read)
            .then(|| read_seat_test_hook::sqlite_error(rusqlite::ffi::SQLITE_IOERR))
    }));
    let ranked = session.switcher_rank_top_indexed("", &[], 50, &CancelToken::new());
    read_seat_test_hook::clear();
    ranked.unwrap();
    session.step_read_clock_for_tests(PAST_THE_SPACING);
}

/// CB-45c fact 13a: a continuation one open of the read connection issued is
/// refused by the next open, with no commit between and with one. A fresh
/// read-only connection reads the same `data_version` before and after a
/// commit (step 0b), so only the open's generation tells the two apart.
#[test]
fn a_cursor_from_one_open_is_refused_by_the_next() {
    for commit_between in [false, true] {
        let (_tmp, session) = tag_vault();
        let first = tag_page(&session, None).unwrap();
        if commit_between {
            session
                .save_text("t0.md", "# Note 0\n\nsaved #tag0\n", None)
                .unwrap();
        }
        force_a_reopen(&session);
        session.take_read_log_for_tests();

        let next = tag_page(&session, first.next_cursor);

        assert!(
            is_stale(&next),
            "a cursor from open 1 offered to open 2 (commit between: {commit_between}): {next:?}"
        );
        assert_eq!(
            session.take_read_log_for_tests(),
            [
                ReadEvent::Opened { generation: 2 },
                ReadEvent::ServedByReader { generation: 2 },
            ],
            "the refusal is the read connection's own answer (commit between: {commit_between})"
        );
    }
}

/// CB-45c fact 13b: a continuation the read connection issued, offered when
/// the session has no read connection, is refused at once, without waiting
/// for the session's connection.
#[test]
fn a_read_connection_cursor_is_refused_after_a_fallback_without_waiting() {
    let (_tmp, session) = tag_vault();
    let first = tag_page(&session, None).unwrap();
    session.disable_read_connection_for_tests();
    let cursor = first.next_cursor;

    let (answered, answer) = std::thread::scope(|scope| {
        let held = session.conn.lock().unwrap();
        let (answer_tx, answer_rx) = mpsc::channel();
        let session = &session;
        scope.spawn(move || {
            let _ = answer_tx.send(tag_page(session, cursor));
        });
        let in_time = answer_rx.recv_timeout(ANSWER_DEADLINE).ok();
        drop(held);
        let answered = in_time.is_some();
        let answer =
            in_time.unwrap_or_else(|| answer_rx.recv_timeout(Duration::from_secs(60)).unwrap());
        (answered, answer)
    });

    assert!(
        answered,
        "the continuation waited for the held session's connection"
    );
    assert!(is_stale(&answer), "{answer:?}");
}

/// CB-45c fact 13d: a commit between two pages refuses the next page, and
/// the refusal keeps the read connection.
#[test]
fn a_commit_between_two_pages_refuses_the_next_and_keeps_the_read_connection() {
    let (tmp, session) = tag_vault();
    for name in ["d1", "d2", "d3"] {
        std::fs::create_dir_all(tmp.path().join("level").join(name)).unwrap();
    }
    session
        .rescan_with_progress(&CancelToken::new(), None)
        .unwrap();
    let tags = tag_page(&session, None).unwrap();
    let level = session
        .list_dir_children_page("level", Paging::first(1), &CancelToken::new())
        .unwrap();
    session.take_read_log_for_tests();
    session
        .save_text("t0.md", "# Note 0\n\nsaved #tag0\n", None)
        .unwrap();

    let tags_next = tag_page(&session, tags.next_cursor);
    let level_next = session.list_dir_children_page(
        "level",
        Paging::after(level.next_cursor.unwrap(), 1),
        &CancelToken::new(),
    );

    assert!(is_stale(&tags_next), "{tags_next:?}");
    assert!(
        matches!(&level_next, Err(VaultError::InvalidArgument { message }) if message.contains("stale")),
        "{level_next:?}"
    );
    let log = session.take_read_log_for_tests();
    assert_eq!(
        log,
        [
            ReadEvent::ServedByReader { generation: 1 },
            ReadEvent::ServedByReader { generation: 1 },
        ],
        "both refusals were the read connection's answers, and it was kept"
    );
}

/// CB-45c fact 13f, under Call J (b): a continuation the read connection
/// issued waits out a read that holds the seat past its 250 ms bound, and is
/// served by the read connection. The log is the proof: a read that did not
/// wait would show no wait, and one held past the bound without a pin would
/// be served by the session's connection (the diff red team's F9 took out a
/// clock reading). The holder keeps the seat for `SEAT_HOLD` from the moment
/// the continuation logs its wait, so the wait outlasts the 250 ms bound
/// however late the continuation's thread starts (Codex round 1).
#[test]
fn a_read_connection_continuation_waits_out_a_held_seat() {
    let (_tmp, session) = tag_vault();
    let first = tag_page(&session, None).unwrap();
    session.take_read_log_for_tests();

    let answer = std::thread::scope(|scope| {
        let (held_tx, held_rx) = mpsc::channel::<()>();
        let session = &session;
        scope.spawn(move || {
            let _seat = session.hold_read_seat_for_tests();
            let _ = held_tx.send(());
            let deadline = Instant::now() + Duration::from_secs(10);
            while !session.read_log_has_for_tests(ReadEvent::WaitingForSeat)
                && Instant::now() < deadline
            {
                std::thread::sleep(Duration::from_millis(5));
            }
            std::thread::sleep(SEAT_HOLD);
        });
        held_rx.recv().unwrap();
        tag_page(session, first.next_cursor)
    });

    let page = answer.expect("the continuation is served after the hold");
    assert_eq!(page.entries.len(), 2);
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::WaitingForSeat,
            ReadEvent::ServedByReader { generation: 1 },
        ]
    );
}

/// CB-45c fact 13f's second case, under Call J (b) (fact 13c's place): a
/// continuation the session's connection issued goes to it without taking
/// the seat. The first page falls back to the session's connection because
/// another read holds the seat past its bound; the second, with the seat
/// still held, goes straight to the session's connection. The log is the
/// proof: a wait for the seat would log one (F9 took out a clock reading).
#[test]
fn a_main_continuation_goes_to_main_without_the_seat() {
    let (_tmp, session) = tag_vault();
    // The read connection opens, so the fallback below is the seat's.
    tag_page(&session, None).unwrap();

    let (first_log, answer, log) = std::thread::scope(|scope| {
        let (held_tx, held_rx) = mpsc::channel::<()>();
        let (done_tx, done_rx) = mpsc::channel::<()>();
        let session = &session;
        scope.spawn(move || {
            let _seat = session.hold_read_seat_for_tests();
            let _ = held_tx.send(());
            let _ = done_rx.recv_timeout(Duration::from_secs(10));
        });
        held_rx.recv().unwrap();
        session.take_read_log_for_tests();
        let first = tag_page(session, None).unwrap();
        let first_log = session.take_read_log_for_tests();
        let answer = tag_page(session, first.next_cursor);
        drop(done_tx);
        (first_log, answer, session.take_read_log_for_tests())
    });

    assert_eq!(
        first_log,
        [
            ReadEvent::WaitingForSeat,
            ReadEvent::ServedByMain(Fallback::SeatBusy),
        ],
        "the first page was the session's connection's"
    );
    let page = answer.expect("the continuation is served by the session's connection");
    assert_eq!(page.entries.len(), 2);
    assert!(
        log.len() == 1 && matches!(log[0], ReadEvent::ServedByMain(_)),
        "served by the session's connection without waiting for the seat: {log:?}"
    );
}

/// Fails every read inside a transaction on the read connection, on this
/// thread, while `run` runs, as SQLite's `SQLITE_IOERR` would.
fn with_failing_reads<T>(run: impl FnOnce() -> T) -> T {
    read_seat_test_hook::install(Box::new(|point| {
        (point == read_seat_test_hook::Point::Read)
            .then(|| read_seat_test_hook::sqlite_error(rusqlite::ffi::SQLITE_IOERR))
    }));
    let answer = run();
    read_seat_test_hook::clear();
    answer
}

/// Asserts that `answer` is the `SQLITE_IOERR` `with_failing_reads` gave.
fn assert_the_failed_read(what: &str, answer: &Result<(), VaultError>) {
    match answer {
        Err(VaultError::Db(crate::db::DbError::Sqlite(rusqlite::Error::SqliteFailure(
            failure,
            _,
        )))) if failure.extended_code == rusqlite::ffi::SQLITE_IOERR => {}
        other => panic!(
            "the {what} continuation whose read failed on the read connection answered {other:?}, not the failure"
        ),
    }
}

/// The merge judge's nit 2 on CB-45c: a continuation the read connection
/// issued, whose read there fails in SQLite, answers that failure, not the
/// stale-cursor refusal, for the tag tree and for a directory level. The
/// failed read retires the connection as before, and nothing runs on the
/// session's connection, which cannot serve that cursor.
#[test]
fn a_read_connection_continuation_answers_a_failed_read_with_the_failure() {
    let expected_log = [
        ReadEvent::Retired { generation: 1 },
        ReadEvent::ServedByReader { generation: 1 },
    ];

    let (_tags_tmp, session) = tag_vault();
    let first = tag_page(&session, None).unwrap();
    session.take_read_log_for_tests();
    let next = with_failing_reads(|| tag_page(&session, first.next_cursor).map(|_| ()));
    assert_the_failed_read("tag tree", &next);
    assert_eq!(
        session.take_read_log_for_tests(),
        expected_log,
        "the tag tree's failed read retired the read connection and was its answer"
    );

    let (level_tmp, session) = tag_vault();
    for name in ["d1", "d2", "d3"] {
        std::fs::create_dir_all(level_tmp.path().join("level").join(name)).unwrap();
    }
    session
        .rescan_with_progress(&CancelToken::new(), None)
        .unwrap();
    let level = session
        .list_dir_children_page("level", Paging::first(1), &CancelToken::new())
        .unwrap();
    session.take_read_log_for_tests();
    let next = with_failing_reads(|| {
        session
            .list_dir_children_page(
                "level",
                Paging::after(level.next_cursor.unwrap(), 1),
                &CancelToken::new(),
            )
            .map(|_| ())
    });
    assert_the_failed_read("directory", &next);
    assert_eq!(
        session.take_read_log_for_tests(),
        expected_log,
        "the directory level's failed read retired the read connection and was its answer"
    );
}

/// The paths of every page of a `list_files` walk in pages of 2, with
/// `between` run after the first page.
fn walk_list_files(session: &VaultSession, between: impl FnOnce()) -> Vec<String> {
    let cancel = CancelToken::new();
    let mut paths = Vec::new();
    let mut page = session
        .list_files(FileFilter::All, Paging::first(2), &cancel)
        .unwrap();
    paths.extend(page.items.iter().map(|file| file.path.clone()));
    between();
    while let Some(cursor) = page.next_cursor.clone() {
        page = session
            .list_files(FileFilter::All, Paging::after(cursor, 2), &cancel)
            .unwrap();
        paths.extend(page.items.iter().map(|file| file.path.clone()));
    }
    paths
}

fn root_notes(names: &[&str]) -> (tempfile::TempDir, VaultSession) {
    scanned(|root| {
        for name in names {
            write(root, &format!("{name}.md"), "# Root\n");
        }
    })
}

/// CB-45c fact 13g, under Call I (a): a `list_files` walk with a commit
/// between two of its pages reads both sides of it. A note renamed back
/// across the cursor's key is listed under neither name, one renamed forward
/// under both. The owner's question and the AR row say so.
#[test]
fn a_list_files_walk_across_a_commit_reads_both_sides_of_it() {
    let (tmp, session) = root_notes(&["a", "c", "e", "m", "y", "z"]);
    let root = tmp.path().to_path_buf();
    let backward = walk_list_files(&session, || {
        std::fs::rename(root.join("y.md"), root.join("b.md")).unwrap();
        session
            .rescan_with_progress(&CancelToken::new(), None)
            .unwrap();
    });
    assert_eq!(backward, ["a.md", "c.md", "e.md", "m.md", "z.md"]);

    let (tmp, session) = root_notes(&["a", "b", "c", "e", "m", "z"]);
    let root = tmp.path().to_path_buf();
    let forward = walk_list_files(&session, || {
        std::fs::rename(root.join("b.md"), root.join("y.md")).unwrap();
        session
            .rescan_with_progress(&CancelToken::new(), None)
            .unwrap();
    });
    assert_eq!(
        forward,
        ["a.md", "b.md", "c.md", "e.md", "m.md", "y.md", "z.md"]
    );
}

/// CB-45c fact 16, under Call F (a): a cache file replaced under a live
/// session (a sync client renaming a copy over it) is never read: the next
/// open of the read connection finds another file, the session has no read
/// connection from then on, and reads are served by the session's
/// connection. The check runs where the cache is held by descriptor (macOS
/// and Linux, 64-bit); on Windows a rename over the open cache is refused.
#[cfg(all(
    any(target_os = "macos", target_os = "linux"),
    target_pointer_width = "64"
))]
#[test]
fn a_cache_replaced_under_the_session_leaves_it_without_a_read_connection() {
    let (tmp, session) = tag_vault();
    tag_page(&session, None).unwrap();
    let cache = tmp.path().join(".slate/cache.sqlite");
    let copy = tmp.path().join(".slate/cache-copy.sqlite");
    std::fs::copy(&cache, &copy).unwrap();
    std::fs::rename(&copy, &cache).unwrap();
    force_a_reopen(&session);
    session.take_read_log_for_tests();

    tag_page(&session, None).unwrap();

    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::NoReadConnection,
            ReadEvent::ServedByMain(Fallback::NoReadConnection),
        ]
    );
}

/// CB-45c, Call F (a), Codex round 1: a cache file replaced just after the
/// session's connection opened it, before the session took its identity, is
/// never read. The identity the session keeps is the one of the file its own
/// connection opened, not the one of the file at the cache's name. Before
/// the fix the session read the identity by name after its open, so it kept
/// the replacement's, and the read connection opened the replacement and
/// served the read.
#[cfg(all(
    any(target_os = "macos", target_os = "linux"),
    target_pointer_width = "64"
))]
#[test]
fn a_cache_replaced_as_the_session_opens_it_leaves_it_without_a_read_connection() {
    let tmp = tempfile::tempdir().unwrap();
    for index in 0..10 {
        write(
            tmp.path(),
            &format!("t{index}.md"),
            &note(index, &format!("#tag{index}")),
        );
    }
    let cache = tmp.path().join(".slate/cache.sqlite");
    let copy = tmp.path().join(".slate/cache-copy.sqlite");
    let replaced = Cell::new(false);
    read_seat_test_hook::install(Box::new(move |point| {
        if point == read_seat_test_hook::Point::Identity && !replaced.replace(true) {
            std::fs::copy(&cache, &copy).unwrap();
            std::fs::rename(&copy, &cache).unwrap();
        }
        None
    }));
    let opened = VaultSession::from_filesystem(tmp.path().to_path_buf());
    read_seat_test_hook::clear();
    let session = opened.expect("the vault opens");
    session.scan_initial(&CancelToken::new()).unwrap();
    session.take_read_log_for_tests();

    tag_page(&session, None).unwrap();

    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::NoReadConnection,
            ReadEvent::ServedByMain(Fallback::NoReadConnection),
        ]
    );
}

/// CB-45c, Call F (a), Codex round 1: a read connection that opened another
/// file is refused even when the session's file is back at the cache's name
/// by the time of the check: a sync client's replacement, and its undoing,
/// around the read connection's open. The check compares the file the open
/// reached, not the file at the name.
#[cfg(all(
    any(target_os = "macos", target_os = "linux"),
    target_pointer_width = "64"
))]
#[test]
fn a_read_connection_that_opened_another_file_is_refused_when_the_name_points_back() {
    let (tmp, session) = tag_vault();
    tag_page(&session, None).unwrap();
    let cache = tmp.path().join(".slate/cache.sqlite");
    let held = tmp.path().join(".slate/cache-held.sqlite");
    let copy = tmp.path().join(".slate/cache-copy.sqlite");
    force_a_reopen(&session);
    session.take_read_log_for_tests();
    // At the reopen, the session's file moves aside and a copy takes its
    // name; once the read connection opened the copy, the session's file
    // goes back to its name.
    let replaced = Cell::new(false);
    let (at_open_cache, at_open_held) = (cache.clone(), held.clone());
    read_seat_test_hook::install(Box::new(move |point| {
        if point == read_seat_test_hook::Point::Open && !replaced.replace(true) {
            std::fs::copy(&at_open_cache, &copy).unwrap();
            std::fs::rename(&at_open_cache, &at_open_held).unwrap();
            std::fs::rename(&copy, &at_open_cache).unwrap();
        }
        None
    }));
    crate::db::reader_open_seam::install(move || std::fs::rename(&held, &cache).unwrap());

    let page = tag_page(&session, None);
    read_seat_test_hook::clear();

    page.unwrap();
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::NoReadConnection,
            ReadEvent::ServedByMain(Fallback::NoReadConnection),
        ]
    );
}

/// CB-45c, Call F (a), the diff red team's F5: when the identity of the cache
/// file cannot be read at the session's open, no open of the read connection
/// can show that it reaches the file the session's connection opened. The
/// session opens and lists, has no read connection, and the session's
/// connection serves its reads. Before the fix the read connection opened
/// unchecked and served the read.
#[cfg(all(
    any(target_os = "macos", target_os = "linux"),
    target_pointer_width = "64"
))]
#[test]
fn a_cache_identity_unread_at_open_leaves_the_session_without_a_read_connection() {
    let tmp = tempfile::tempdir().unwrap();
    for index in 0..10 {
        write(
            tmp.path(),
            &format!("t{index}.md"),
            &note(index, &format!("#tag{index}")),
        );
    }
    read_seat_test_hook::install(Box::new(|point| {
        (point == read_seat_test_hook::Point::Identity)
            .then(|| read_seat_test_hook::sqlite_error(rusqlite::ffi::SQLITE_IOERR))
    }));
    let opened = VaultSession::from_filesystem(tmp.path().to_path_buf());
    read_seat_test_hook::clear();
    let session = opened.expect("the vault opens without the cache file's identity");
    session.scan_initial(&CancelToken::new()).unwrap();
    session.take_read_log_for_tests();

    let page = tag_page(&session, None).unwrap();

    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::NoReadConnection,
            ReadEvent::ServedByMain(Fallback::NoReadConnection),
        ]
    );
    assert_eq!(
        page.total_entries, 10,
        "the session's connection lists the tags"
    );
}
