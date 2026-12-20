// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Plan 47 CB-45d (#1718, CB-45's design, phase 3): full-text search, the
//! sidebar filter and the untagged list read through the session's read
//! connection, so they do not wait behind a scan that holds the session's
//! connection.
//!
//! Every fact that parks a scan, holds the session's connection or holds the
//! read seat does it in a scope that releases it on every way out, and reads
//! on another thread under a deadline, so a read that waits for a held
//! connection fails at its deadline instead of hanging the run.

use super::read_connection::{
    CANCELLED_ANSWER_BOUND, read_connection_is_idle, truncate_checkpoint,
};
use super::tree_read_connection::{
    ANSWER_DEADLINE, PAST_THE_SPACING, assert_answered_behind_the_park, change_outside, note,
    read_behind_a_park, root_notes, scanned, served_by_the_read_connection, tree_vault, write,
};
use super::*;
use crate::session::read_seat::{Fallback, read_seat_test_hook};
use std::path::Path;
use std::sync::mpsc;
use std::time::{Duration, Instant};

fn search(
    session: &VaultSession,
    query: &str,
    scope: crate::SearchScope,
) -> Result<crate::QueryResultSet, VaultError> {
    session.full_text_search(query, &scope, &CancelToken::new())
}

fn filter(
    session: &VaultSession,
    query: &str,
    scope_dir: Option<&str>,
    scope_tag: Option<&str>,
    paging: Paging,
) -> Result<SidebarFilterPage, VaultError> {
    session.filter_files(query, scope_dir, scope_tag, &[], paging)
}

fn paths(page: &SidebarFilterPage) -> Vec<&str> {
    page.files.iter().map(|file| file.path.as_str()).collect()
}

/// [`tree_vault`]'s two folders (forty notes tagged `#keep` in `f`, five
/// tagged `#gonetag` in `gone`) and one note with no tag, `gone/plain.md`,
/// which [`change_outside`] removes with its folder.
fn vault_with_an_untagged_note() -> (tempfile::TempDir, VaultSession) {
    scanned(|root| {
        for index in 0..40 {
            write(root, &format!("f/n{index:02}.md"), &note(index, "#keep"));
        }
        for index in 0..5 {
            write(root, &format!("gone/g{index}.md"), &note(index, "#gonetag"));
        }
        write(root, "gone/plain.md", "# Plain\n\nNo tag here.\n");
    })
}

/// A moved read with what it answers before the scan (`true`) and after it
/// (`false`) on its vault changed by [`change_outside`].
type Probe = (
    &'static str,
    fn() -> (tempfile::TempDir, VaultSession),
    fn(&VaultSession) -> bool,
);

/// `full_text_search` in each scope it serves: the vault, a folder, a tag
/// with a query and a tag with none.
fn search_probes() -> [Probe; 4] {
    [
        ("full_text_search in the vault", tree_vault, |s| {
            let found = search(s, "gonetag", crate::SearchScope::Vault).unwrap();
            found.rows.iter().any(|row| row.path == "gone/g0.md")
        }),
        ("full_text_search in a folder", tree_vault, |s| {
            let found = search(s, "note", crate::SearchScope::Folder("gone".into())).unwrap();
            found.rows.iter().any(|row| row.path == "gone/g0.md")
        }),
        ("full_text_search in a tag", tree_vault, |s| {
            let found = search(s, "note", crate::SearchScope::Tag("gonetag".into())).unwrap();
            found.rows.iter().any(|row| row.path == "gone/g0.md")
        }),
        ("full_text_search listing a tag", tree_vault, |s| {
            let found = search(s, "", crate::SearchScope::Tag("gonetag".into())).unwrap();
            found.rows.iter().any(|row| row.path == "gone/g0.md")
        }),
    ]
}

/// `filter_files` by a name, under a tag scope and under a folder scope.
fn filter_probes() -> [Probe; 3] {
    [
        ("filter_files by a name", tree_vault, |s| {
            let page = filter(s, "g0", None, None, Paging::first(100)).unwrap();
            page.total == 1 && paths(&page) == ["gone/g0.md"]
        }),
        ("filter_files under a tag", tree_vault, |s| {
            let page = filter(s, "", None, Some("gonetag"), Paging::first(100)).unwrap();
            page.total == 5
        }),
        ("filter_files under a folder", tree_vault, |s| {
            let page = filter(s, "", Some("f"), None, Paging::first(100)).unwrap();
            page.files.iter().any(|file| file.path == "f/n00.md")
        }),
    ]
}

fn untagged_probes() -> [Probe; 1] {
    [("untagged_files", vault_with_an_untagged_note, |s| {
        let page = s.untagged_files(Paging::first(100)).unwrap();
        page.total == 1 && paths(&page) == ["gone/plain.md"]
    })]
}

fn every_probe() -> Vec<Probe> {
    let mut probes = Vec::new();
    probes.extend(search_probes());
    probes.extend(filter_probes());
    probes.extend(untagged_probes());
    probes
}

fn reads_answer_while_a_scan_holds_the_writer(probes: &[Probe]) {
    for (name, vault, read) in probes {
        let (tmp, session) = vault();
        assert!(read(&session), "{name}: premise, before the change");
        change_outside(tmp.path());
        let behind = read_behind_a_park(&session, "file", read);
        assert_answered_behind_the_park(name, "file", &behind, true, |answer| *answer);
        assert!(
            !read(&session),
            "{name}: the scan's result once it committed"
        );
    }
}

/// CB-45d fact 1: a search issued while a scan holds the session's
/// connection answers from the read connection, with the index as it stood
/// before the scan, in every scope.
#[test]
fn full_text_search_answers_while_a_scan_holds_the_writer() {
    reads_answer_while_a_scan_holds_the_writer(&search_probes());
}

/// CB-45d fact 1: the sidebar filter, the same.
#[test]
fn filter_files_answers_while_a_scan_holds_the_writer() {
    reads_answer_while_a_scan_holds_the_writer(&filter_probes());
}

/// CB-45d fact 1: the untagged list, the same.
#[test]
fn untagged_files_answers_while_a_scan_holds_the_writer() {
    reads_answer_while_a_scan_holds_the_writer(&untagged_probes());
}

/// CB-45d fact 2: the three reads, issued after the scan's commit while its
/// maintenance still holds the session's connection, answer the scan's
/// result from the read connection.
#[test]
fn the_search_and_filter_reads_after_a_scans_commit_see_its_result_while_it_holds_the_writer() {
    for (name, vault, read) in every_probe() {
        let (tmp, session) = vault();
        change_outside(tmp.path());
        let behind = read_behind_a_park(&session, "maintenance", read);
        assert_answered_behind_the_park(name, "maintenance", &behind, false, |answer| *answer);
    }
}

/// CB-45d fact 3: each read answers the same from either connection: rows,
/// order, totals, summaries, snippets and scores, and a filter's second
/// page from a cursor the other connection issued.
#[test]
fn the_moved_reads_answer_the_same_from_either_connection() {
    let (_tmp, session) = vault_with_an_untagged_note();
    let scopes = [
        ("note", crate::SearchScope::Vault),
        ("note", crate::SearchScope::Folder("f".into())),
        ("note", crate::SearchScope::Tag("keep".into())),
        ("", crate::SearchScope::Tag("keep".into())),
    ];
    let read = |session: &VaultSession, cursor: Option<String>| {
        let searches: Vec<_> = scopes
            .iter()
            .map(|(query, scope)| search(session, query, scope.clone()).unwrap())
            .collect();
        let first = filter(session, "n", None, None, Paging::first(2)).unwrap();
        let cursor = cursor.or_else(|| first.next_cursor.clone()).unwrap();
        let second = filter(session, "n", None, None, Paging::after(cursor, 2)).unwrap();
        let tagged = filter(session, "", None, Some("keep"), Paging::first(100)).unwrap();
        let untagged = session.untagged_files(Paging::first(100)).unwrap();
        (searches, first, second, tagged, untagged)
    };

    session.take_read_log_for_tests();
    let on_the_read_connection = read(&session, None);
    let log = session.take_read_log_for_tests();
    assert!(
        served_by_the_read_connection(&log),
        "every read was served by the read connection: {log:?}"
    );
    assert_eq!(on_the_read_connection.0[0].rows.len(), 45);
    assert_eq!(on_the_read_connection.3.total, 40);
    assert_eq!(on_the_read_connection.4.total, 1);

    session.disable_read_connection_for_tests();
    let issued_by_the_read_connection = on_the_read_connection.1.next_cursor.clone();
    let on_the_sessions = read(&session, issued_by_the_read_connection);
    let log = session.take_read_log_for_tests();
    assert!(
        log.iter().all(|event| matches!(
            event,
            ReadEvent::ServedByMain(Fallback::NoReadConnection) | ReadEvent::NoReadConnection
        )),
        "every read was served by the session's connection: {log:?}"
    );
    assert_eq!(on_the_read_connection, on_the_sessions);
}

/// The sidebar filter's name function, on the read connection, answers a
/// disk error: the filter's statement fails there after its parameters were
/// bound.
fn fail_the_filter_on_the_read_connection(session: &VaultSession) {
    use rusqlite::functions::FunctionFlags;
    session
        .with_read_connection_for_tests(|conn| {
            conn.create_scalar_function(
                "slate_effective_name_key",
                4,
                FunctionFlags::SQLITE_UTF8 | FunctionFlags::SQLITE_DETERMINISTIC,
                |_| -> rusqlite::Result<Option<String>> {
                    Err(read_seat_test_hook::sqlite_error(
                        rusqlite::ffi::SQLITE_IOERR,
                    ))
                },
            )
        })
        .expect("the session has a read connection")
        .expect("the function is replaced");
}

/// CB-45d fact 3, its second half: a filter read that fails on the read
/// connection runs again on the session's connection, and the page it
/// answers is the page one run answers. The read seat's closure may run
/// once on each connection, so nothing it binds may be used up by the first
/// run.
#[test]
fn a_filter_read_that_runs_twice_answers_as_one_run() {
    let (_tmp, session) = vault_with_an_untagged_note();
    type FilterRead = fn(&VaultSession) -> SidebarFilterPage;
    let reads: [(&str, FilterRead); 2] = [
        ("filter_files", |s| {
            filter(s, "n0 #keep", None, None, Paging::first(3)).unwrap()
        }),
        ("untagged_files", |s| {
            s.untagged_files(Paging::first(3)).unwrap()
        }),
    ];
    for (generation, (name, read)) in reads.into_iter().enumerate() {
        let generation = generation as u64 + 1;
        fail_the_filter_on_the_read_connection(&session);
        session.take_read_log_for_tests();

        let ran_twice = read(&session);

        assert_eq!(
            session.take_read_log_for_tests(),
            [
                ReadEvent::Retired { generation },
                ReadEvent::ServedByMain(Fallback::ConnectionFailed),
            ],
            "{name} failed on the read connection and ran again on the session's"
        );
        let once = read(&session);
        assert_eq!(
            session.take_read_log_for_tests(),
            [ReadEvent::ServedByMain(Fallback::OpenSpacing)],
            "{name}: one run, on the session's connection"
        );
        assert_eq!(ran_twice, once, "{name}");
        assert!(ran_twice.total > 0, "{name}: {ran_twice:?}");
        session.step_read_clock_for_tests(PAST_THE_SPACING);
    }
}

/// Runs `read` on another thread while this thread holds the session's
/// connection, and answers what came within [`ANSWER_DEADLINE`].
fn read_while_the_writer_is_held<T: Send>(
    session: &VaultSession,
    read: impl FnOnce(&VaultSession) -> T + Send,
) -> Option<T> {
    std::thread::scope(|scope| {
        let held = session.conn.lock().unwrap();
        let (answer_tx, answer_rx) = mpsc::channel();
        scope.spawn(move || {
            let _ = answer_tx.send(read(session));
        });
        let in_time = answer_rx.recv_timeout(ANSWER_DEADLINE).ok();
        drop(held);
        in_time
    })
}

/// CB-45d fact 4: a query the full-text index refuses is the read's own
/// answer. It is given from the read connection while the session's
/// connection is held, with core's sentence, and the read connection is
/// kept: nothing is retired and nothing runs again.
#[test]
fn a_search_the_index_refuses_keeps_the_read_connection() {
    let (_tmp, session) = tree_vault();
    search(&session, "note", crate::SearchScope::Vault).unwrap();
    session.take_read_log_for_tests();

    let refused = read_while_the_writer_is_held(&session, |session| {
        search(session, "unbalanced\"", crate::SearchScope::Vault)
    });

    match refused {
        Some(Err(VaultError::InvalidQuery { message })) => {
            assert_eq!(message, crate::a11y::SEARCH_QUERY_UNREADABLE);
        }
        other => panic!(
            "a refused search answers InvalidQuery while the session's connection is held: {:?}",
            other.map(|answer| answer.map(|found| found.rows.len()))
        ),
    }
    assert_eq!(
        session.take_read_log_for_tests(),
        [ReadEvent::ServedByReader { generation: 1 }],
        "the refusal was the read connection's own answer"
    );
    search(&session, "note", crate::SearchScope::Vault).unwrap();
    assert_eq!(
        session.take_read_log_for_tests(),
        [ReadEvent::ServedByReader { generation: 1 }],
        "the next search is served by the same open"
    );
}

/// Runs a search on another thread while this thread holds the session's
/// connection and, with `hold_the_seat`, the read seat; once the search has
/// logged `reached`, cancels its token and answers what came within
/// [`CANCELLED_ANSWER_BOUND`] of the cancel, and what the log held. Both are
/// released before the scope ends, so a search that never stops waiting
/// fails the fact and does not hang it.
fn search_cancelled_once_it_logs(
    session: &VaultSession,
    reached: ReadEvent,
    hold_the_seat: bool,
) -> (
    Result<Result<crate::QueryResultSet, VaultError>, mpsc::RecvTimeoutError>,
    Vec<ReadEvent>,
) {
    let cancel = CancelToken::new();
    let (answer_tx, answer_rx) = mpsc::channel();
    let token = cancel.clone();
    std::thread::scope(|scope| {
        let seat = hold_the_seat.then(|| session.hold_read_seat_for_tests());
        let conn = session.conn.lock().unwrap();
        scope.spawn(move || {
            let _ = answer_tx.send(session.full_text_search(
                "note",
                &crate::SearchScope::Vault,
                &token,
            ));
        });
        let mut log = Vec::new();
        let started = Instant::now();
        while !log.contains(&reached) && started.elapsed() < ANSWER_DEADLINE {
            log.extend(session.take_read_log_for_tests());
            std::thread::sleep(Duration::from_millis(2));
        }
        cancel.cancel();
        let answered = answer_rx.recv_timeout(CANCELLED_ANSWER_BOUND);
        drop(conn);
        drop(seat);
        (answered, log)
    })
}

/// CB-45d fact 5: a search that waits, for the read seat or for the
/// session's connection, stops waiting when its token is cancelled. Before
/// the move it waited for the session's connection with no way out.
#[test]
fn a_search_cancelled_while_it_waits_is_cancelled() {
    // For the seat: the read connection is open, and both the seat and the
    // session's connection are held.
    let (_tmp, session) = tree_vault();
    search(&session, "note", crate::SearchScope::Vault).unwrap();
    session.take_read_log_for_tests();
    let (answered, log) = search_cancelled_once_it_logs(&session, ReadEvent::WaitingForSeat, true);
    assert!(
        matches!(answered, Ok(Err(VaultError::Cancelled))),
        "waiting for the seat: {:?}",
        answered.map(|answer| answer.map(|found| found.rows.len()))
    );
    // The seat's wait is 250 ms of real time. A fact thread that reads the
    // log later than that finds the search already sent to the session's
    // connection, whose wait the token ends too; no connection served it.
    assert!(
        matches!(
            log.as_slice(),
            [ReadEvent::WaitingForSeat]
                | [
                    ReadEvent::WaitingForSeat,
                    ReadEvent::ServedByMain(Fallback::SeatBusy)
                ]
        ),
        "the search waited on the seat and was cancelled in a wait, and the read connection never served it: {log:?}"
    );

    // For the session's connection: the session has no read connection.
    let (_tmp, session) = tree_vault();
    session.disable_read_connection_for_tests();
    session.take_read_log_for_tests();
    let waiting = ReadEvent::ServedByMain(Fallback::NoReadConnection);
    let (answered, log) = search_cancelled_once_it_logs(&session, waiting, false);
    assert_eq!(
        log,
        [waiting],
        "the search reached its wait for the session's connection"
    );
    assert!(
        matches!(answered, Ok(Err(VaultError::Cancelled))),
        "waiting for the session's connection: {:?}",
        answered.map(|answer| answer.map(|found| found.rows.len()))
    );
}

/// CB-45d fact 7: a filter that does not parse, and a filter with nothing
/// to filter by, are answered before the read: with the seat and the
/// session's connection both held, each answers at once.
#[test]
fn an_invalid_filter_never_takes_the_seat() {
    let (_tmp, session) = tree_vault();
    session.take_read_log_for_tests();
    for query in ["-", ""] {
        let answer = {
            let _seat = session.hold_read_seat_for_tests();
            read_while_the_writer_is_held(&session, |session| {
                filter(session, query, None, None, Paging::first(10))
            })
        };
        assert!(
            matches!(answer, Some(Err(VaultError::InvalidQuery { .. }))),
            "{query:?}: {:?}",
            answer.map(|page| page.map(|page| page.total))
        );
    }
    let log = session.take_read_log_for_tests();
    assert!(
        log.is_empty(),
        "neither filter reached the read seat: {log:?}"
    );
}

/// SQLite's row trace: cancels the token registered as its context.
unsafe extern "C" fn cancel_at_a_row(
    _event: std::os::raw::c_uint,
    context: *mut std::os::raw::c_void,
    _statement: *mut std::os::raw::c_void,
    _unused: *mut std::os::raw::c_void,
) -> std::os::raw::c_int {
    // SAFETY: the context is the token `search_cancelled_at_its_first_row`
    // registered, which it keeps until it has removed this trace.
    let token = unsafe { &*context.cast::<CancelToken>() };
    token.cancel();
    0
}

/// Runs a search whose token is cancelled as the read connection returns
/// the statement's first row, so the search's own check between rows
/// answers, with the statement stepped and not at its end.
fn search_cancelled_at_its_first_row(
    session: &VaultSession,
    query: &str,
    scope: &crate::SearchScope,
) -> Result<crate::QueryResultSet, VaultError> {
    let cancel = CancelToken::new();
    // Whether the session had a read connection to set the trace on.
    let trace = |mask, hook| {
        session
            .with_read_connection_for_tests(|reader| {
                // SAFETY: the handle is the read connection's own, and the
                // context is `cancel`, which outlives the trace: the guard
                // below removes it before `cancel` goes.
                unsafe {
                    rusqlite::ffi::sqlite3_trace_v2(
                        reader.handle(),
                        mask,
                        hook,
                        std::ptr::from_ref::<CancelToken>(&cancel).cast_mut().cast(),
                    );
                }
            })
            .is_some()
    };
    struct Untrace<F: Fn()>(F);
    impl<F: Fn()> Drop for Untrace<F> {
        fn drop(&mut self) {
            (self.0)();
        }
    }
    assert!(
        trace(rusqlite::ffi::SQLITE_TRACE_ROW, Some(cancel_at_a_row)),
        "premise: the session has a read connection"
    );
    // A read connection the search retired was closed, and its trace with
    // it; with none left there is nothing to remove, and the guard must not
    // panic while a failed fact unwinds.
    let _untrace = Untrace(|| {
        let _ = trace(0, None);
    });
    session.full_text_search(query, scope, &cancel)
}

/// CB-45d fact 8: a search that ends early leaves the read connection idle,
/// with no statement stepping and nothing pinning the log: one cancelled
/// inside its statement, and one cancelled between two rows, whose statement
/// was stepped and is not at its end. So does a filter page that was read to
/// its end. The seat's own rule is CB-45b's fact 4; this guards the
/// statements these reads run inside it.
#[test]
fn a_search_cancelled_inside_its_statement_leaves_the_read_connection_idle() {
    // Forty notes tagged `#keep` in `f`, and two notes with no tag.
    let (_tmp, session) = scanned(|root| {
        for index in 0..40 {
            write(root, &format!("f/n{index:02}.md"), &note(index, "#keep"));
        }
        write(root, "plain0.md", "# Plain\n\nA note with no tag.\n");
        write(root, "plain1.md", "# Plain\n\nA note with no tag.\n");
    });
    let held_free = |when: &str| {
        assert_eq!(
            read_connection_is_idle(&session),
            Some(true),
            "{when}: the read connection is open and idle"
        );
        let (busy, log, _) = truncate_checkpoint(&session);
        assert_eq!(
            (busy, log),
            (0, 0),
            "{when}: the checkpoint emptied the log"
        );
    };

    for (query, scope) in [
        ("note", crate::SearchScope::Vault),
        ("note", crate::SearchScope::Folder("f".into())),
        ("note", crate::SearchScope::Tag("keep".into())),
        ("", crate::SearchScope::Tag("keep".into())),
    ] {
        // A small vault's statement ends inside the handler's usual interval.
        crate::session::directory_page::progress_interval_test_hook::set(Some(1));
        let cancel = CancelToken::new();
        let trip = cancel.clone();
        crate::session::directory_page::progress_test_hook::install(Box::new(move || {
            trip.cancel()
        }));
        let inside = session.full_text_search(query, &scope, &cancel);
        crate::session::directory_page::progress_test_hook::clear();
        crate::session::directory_page::progress_interval_test_hook::set(None);
        assert!(
            matches!(inside, Err(VaultError::Cancelled)),
            "{scope:?}: {:?}",
            inside.map(|found| found.rows.len())
        );
        held_free(&format!("after a search of {scope:?} cancelled inside"));

        let between = search_cancelled_at_its_first_row(&session, query, &scope);
        assert!(
            matches!(between, Err(VaultError::Cancelled)),
            "{scope:?}: {:?}",
            between.map(|found| found.rows.len())
        );
        held_free(&format!(
            "after a search of {scope:?} cancelled between rows"
        ));
    }

    let page = filter(&session, "n", None, None, Paging::first(2)).unwrap();
    assert!(page.next_cursor.is_some(), "the page left rows unread");
    held_free("after a filter page");
    let page = session.untagged_files(Paging::first(1)).unwrap();
    assert!(page.next_cursor.is_some(), "the page left a row unread");
    held_free("after an untagged page");

    let log = session.take_read_log_for_tests();
    assert!(
        !log.iter().any(|event| matches!(
            event,
            ReadEvent::Retired { .. } | ReadEvent::ServedByMain(_)
        )),
        "every read was the read connection's, and none retired it: {log:?}"
    );
}

fn every_md(session: &VaultSession, cursor: Option<String>) -> SidebarFilterPage {
    filter(session, "ext:md", None, None, Paging { cursor, limit: 2 }).unwrap()
}

/// What a filter walk in pages of 2 lists when its first page is read while
/// a scan of `outside`'s changes is parked at its first file, and the rest
/// after the scan committed: the paths, the first page's total, and the last
/// page's total and summary.
fn filter_walk_begun_during_a_scan(
    names: &[&str],
    outside: impl FnOnce(&Path),
) -> (Vec<String>, u64, u64, String) {
    let (tmp, session) = root_notes(names);
    outside(tmp.path());
    let behind = read_behind_a_park(&session, "file", |session| every_md(session, None));
    assert!(
        behind.answered_while_parked,
        "the walk's first page did not answer within {ANSWER_DEADLINE:?} while the scan held the session's connection"
    );
    assert!(
        served_by_the_read_connection(&behind.log),
        "{:?}",
        behind.log
    );
    let mut page = behind.answer;
    let first_total = page.total;
    let mut listed: Vec<String> = page.files.iter().map(|file| file.path.clone()).collect();
    while let Some(cursor) = page.next_cursor.clone() {
        page = every_md(&session, Some(cursor));
        listed.extend(page.files.iter().map(|file| file.path.clone()));
    }
    (listed, first_total, page.total, page.audio_summary)
}

/// CB-45d fact 9, under Call 5 (a): the filter's cursor names no snapshot,
/// so a walk whose first page is read during a scan and whose later pages
/// are read after its commit lists both sides of it. A note renamed to a
/// later name is listed under both names, one renamed to an earlier name
/// under neither, one whose title moved it later is listed twice under its
/// one path, and the later pages carry the commit's total and summary. The
/// Mac's list pane and its Load More walk so; the owner's question and the
/// AR row say so.
#[test]
fn a_filter_walk_begun_during_a_scan_reads_both_sides_of_its_commit() {
    let (forward, first_total, last_total, summary) =
        filter_walk_begun_during_a_scan(&["a", "b", "c", "e", "m", "z"], |root| {
            std::fs::rename(root.join("b.md"), root.join("y.md")).unwrap();
            std::fs::write(root.join("zz.md"), "# Root\n").unwrap();
        });
    assert_eq!(
        forward,
        [
            "a.md", "b.md", "c.md", "e.md", "m.md", "y.md", "z.md", "zz.md"
        ],
        "a note renamed to a later name is listed under both"
    );
    assert_eq!(
        (first_total, last_total, summary.as_str()),
        (6, 7, "7 results."),
        "the first page counts the index before the scan, the last the scan's"
    );

    let (backward, ..) = filter_walk_begun_during_a_scan(&["a", "c", "e", "m", "y", "z"], |root| {
        std::fs::rename(root.join("y.md"), root.join("b.md")).unwrap();
    });
    assert_eq!(
        backward,
        ["a.md", "c.md", "e.md", "m.md", "z.md"],
        "a note renamed to an earlier name is listed under neither"
    );

    let (retitled, ..) = filter_walk_begun_during_a_scan(&["a", "b", "c", "e", "m", "z"], |root| {
        std::fs::write(root.join("b.md"), "---\ntitle: y\n---\n# Root\n").unwrap();
    });
    assert_eq!(
        retitled,
        ["a.md", "b.md", "c.md", "e.md", "m.md", "b.md", "z.md"],
        "a note whose title moved it later is listed twice under its one path"
    );
}

/// CB-45d fact 11, under Call 10: a search of a damaged full-text index
/// answers the database's error, as before. It meets the damage on the read
/// connection first, which is retired, and the search runs again on the
/// session's connection for its answer. Until the spacing has passed, the
/// other reads are served by the session's connection; then the read
/// connection opens again.
#[test]
fn a_search_of_a_damaged_index_retires_the_read_connection_and_answers_from_the_sessions() {
    let (_tmp, session) = tree_vault();
    assert_eq!(
        search(&session, "note", crate::SearchScope::Vault)
            .unwrap()
            .rows
            .len(),
        50,
        "premise: indexed, and the read connection is open"
    );
    {
        let conn = session.conn.lock().unwrap();
        // As `search.rs` damages it: FTS5's leaves have ids above 10.
        let zeroed = conn
            .execute(
                "UPDATE files_fts_data SET block = X'0000000000000000' WHERE id > 10",
                [],
            )
            .unwrap();
        assert!(zeroed > 0, "premise: the index has leaves to damage");
    }
    session.take_read_log_for_tests();

    let answer = search(&session, "note", crate::SearchScope::Vault);

    match answer {
        Err(error @ VaultError::Db(_)) => {
            let detail = crate::a11y::vault_error_detail(&error);
            assert!(detail.contains("corruption"), "{detail}");
        }
        other => panic!(
            "a damaged index must be Db, got {:?}",
            other.map(|found| found.rows.len())
        ),
    }
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::Retired { generation: 1 },
            ReadEvent::ServedByMain(Fallback::ConnectionFailed),
        ],
        "the read connection met the damage, was retired, and the session's connection answered"
    );

    let level = |session: &VaultSession| {
        session
            .list_dir_children_page("f", Paging::first(10), &CancelToken::new())
            .unwrap()
            .files
            .len()
    };
    assert_eq!(level(&session), 10);
    assert_eq!(
        session.take_read_log_for_tests(),
        [ReadEvent::ServedByMain(Fallback::OpenSpacing)],
        "inside the spacing another read is served by the session's connection"
    );
    session.step_read_clock_for_tests(PAST_THE_SPACING);
    assert_eq!(level(&session), 10);
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::Opened { generation: 2 },
            ReadEvent::ServedByReader { generation: 2 },
        ],
        "past the spacing the read connection opens again"
    );
}
