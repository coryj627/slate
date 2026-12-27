// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Plan 47 CB-45b (#1718, CB-45's design): Quick Open's rank reads through a
//! read-only second connection, so it does not wait behind a scan or a write
//! that holds the session's connection.
//!
//! Every fact that holds the session's connection or parks a scan does it on
//! its own thread or in a scope that releases it on every way out, and ranks
//! on another thread under a deadline, so a defect that falls back to a
//! held connection fails at its deadline instead of hanging the run.

use super::common::make_vault;
use super::oplog_logging::{TEST_LOCK, capture_buffer, clear_this_thread, drain_this_thread};
use super::*;
use crate::session::read_seat::{
    Fallback, ReadSource, idle, read_seat_test_hook, read_seat_timing_test_hook,
};
use std::cell::Cell;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
use std::sync::mpsc;
use std::time::{Duration, Instant};

/// How long a rank may take while the writer is held. An idle rank of a
/// small vault takes a few milliseconds (CB-45b's step 0: 3 to 54 ms medians
/// at 10,000 notes).
pub(super) const ANSWER_DEADLINE: Duration = Duration::from_millis(1_000);

/// One step past the read seat's one-second spacing.
const PAST_THE_SPACING: Duration = Duration::from_millis(1_001);

/// How long a fact waits, once it has cancelled a rank that waits for the
/// seat or for the session's connection, for the rank to answer. The waits
/// poll their token every 20 ms; the bound leaves room for a loaded runner
/// to schedule the rank's thread, and a wait that does not watch its token
/// still never answers within it (the merge judge's minor 1).
pub(super) const CANCELLED_ANSWER_BOUND: Duration = Duration::from_millis(1_000);

/// How long a cancellation fact sleeps between seeing the rank reach its
/// wait and cancelling it: a test thread descheduled past the seat's 250 ms
/// bound (1955/7273898338.3). Only a missing cancellation may fail a fact
/// that sleeps it.
const DESCHEDULED: Duration = Duration::from_millis(300);

fn note(index: usize) -> String {
    format!(
        "# Note {index}\n\nBody of note {index} with #tag{}.\n",
        index % 7
    )
}

/// A vault of `notes` notes, scanned once.
fn scanned_vault(notes: usize) -> (tempfile::TempDir, VaultSession) {
    let (tmp, session) = make_vault(|provider| {
        for index in 0..notes {
            provider
                .write_file(&format!("note{index:03}.md"), note(index).as_bytes())
                .unwrap();
        }
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    (tmp, session)
}

/// Writes `count` new notes outside Slate, for the next rescan to add.
fn add_outside(root: &std::path::Path, count: usize) {
    for index in 0..count {
        std::fs::write(root.join(format!("outside{index:03}.md")), note(index)).unwrap();
    }
}

fn rank(session: &VaultSession) -> Result<crate::switcher::SwitcherRankPage, VaultError> {
    session.switcher_rank_top_indexed("", &[], 50, &CancelToken::new())
}

/// A TRUNCATE checkpoint from the session's connection: `(busy, log
/// frames, checkpointed frames)`. Busy means a reader pins the log.
pub(super) fn truncate_checkpoint(session: &VaultSession) -> (i64, i64, i64) {
    session
        .conn
        .lock()
        .unwrap()
        .query_row("PRAGMA wal_checkpoint(TRUNCATE)", [], |row| {
            Ok((row.get(0)?, row.get(1)?, row.get(2)?))
        })
        .unwrap()
}

/// Whether the read connection is open and outside any transaction with
/// nothing stepping, read without opening one.
pub(super) fn read_connection_is_idle(session: &VaultSession) -> Option<bool> {
    let seat = session.hold_read_seat_for_tests();
    seat.connection().map(idle)
}

/// Runs `hook` on the calling thread for the length of `body`.
fn with_hook<R>(
    hook: impl Fn(read_seat_test_hook::Point) -> Option<rusqlite::Error> + 'static,
    body: impl FnOnce() -> R,
) -> R {
    struct Clear;
    impl Drop for Clear {
        fn drop(&mut self) {
            read_seat_test_hook::clear();
        }
    }
    read_seat_test_hook::install(Box::new(hook));
    let _clear = Clear;
    body()
}

/// What a rank issued while a rescan was parked answered.
pub(super) struct RankBehindAPark {
    /// Whether the rank answered before the deadline, with the park still
    /// held.
    pub(super) answered_while_parked: bool,
    /// The rank's answer, whenever it came.
    pub(super) answer: Result<crate::switcher::SwitcherRankPage, VaultError>,
    /// The rescan's own report.
    pub(super) report: ScanReport,
}

/// Parks a rescan of `session` at its first `point` (the scan's thread holds
/// the session's connection there), issues `query`'s rank on another
/// thread, waits for it up to `deadline` with the park held, then releases
/// the park on every way out and collects both.
pub(super) fn rank_while_a_rescan_is_parked(
    session: &VaultSession,
    point: &'static str,
    query: &str,
    deadline: Duration,
) -> RankBehindAPark {
    let (parked_tx, parked_rx) = mpsc::channel::<()>();
    let (release_tx, release_rx) = mpsc::channel::<()>();
    let (answer_tx, answer_rx) = mpsc::channel();
    std::thread::scope(|scope| {
        let scan = scope.spawn(move || {
            let fired = Cell::new(false);
            scan_point_test_hook::install(Box::new(move |at| {
                if at == point && !fired.replace(true) {
                    let _ = parked_tx.send(());
                    // Released when the test drops its sender, or after 30 s.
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
            let _ = answer_tx.send(session.switcher_rank_top_indexed(
                query,
                &[],
                50,
                &CancelToken::new(),
            ));
        });
        let while_parked = answer_rx.recv_timeout(deadline).ok();
        drop(release);
        let answered_while_parked = while_parked.is_some();
        let answer = match while_parked {
            Some(answer) => answer,
            None => answer_rx
                .recv_timeout(Duration::from_secs(60))
                .expect("the rank answered once the park was released"),
        };
        let report = scan.join().unwrap().expect("the rescan");
        RankBehindAPark {
            answered_while_parked,
            answer,
            report,
        }
    })
}

/// CB-45b fact 1: the session's first rank, so it is the one that opens the
/// read connection, issued while a rescan is parked at its first file with
/// the session's connection held, answers before the park is released,
/// from the index as it stood before the scan.
#[test]
fn a_quick_open_rank_answers_while_a_scan_holds_the_writer() {
    let (tmp, session) = scanned_vault(50);
    add_outside(tmp.path(), 10);

    let ranked = rank_while_a_rescan_is_parked(&session, "file", "", ANSWER_DEADLINE);

    assert!(
        ranked.answered_while_parked,
        "the rank did not answer within {ANSWER_DEADLINE:?} while the scan held the session's connection"
    );
    let page = ranked.answer.expect("the rank");
    assert_eq!(page.total, 50, "the index as it stood before the scan");
    assert_eq!(ranked.report.files_seen, 60);
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::Opened { generation: 1 },
            ReadEvent::ServedByReader { generation: 1 },
        ],
        "the first rank opened the read connection while the scan held the writer"
    );
    let after = rank(&session).unwrap();
    assert_eq!(after.total, 60, "the scan's result once it committed");
}

/// CB-45b fact 2: a rank issued after the scan's commit, while the scan
/// still holds the session's connection for its maintenance, answers before
/// the park is released, from the scan's result.
#[test]
fn a_quick_open_rank_after_a_scans_commit_sees_its_result_while_it_holds_the_writer() {
    let (tmp, session) = scanned_vault(50);
    add_outside(tmp.path(), 10);

    let ranked = rank_while_a_rescan_is_parked(&session, "maintenance", "", ANSWER_DEADLINE);

    assert!(
        ranked.answered_while_parked,
        "the rank did not answer within {ANSWER_DEADLINE:?} while the scan's maintenance held the session's connection"
    );
    let page = ranked.answer.expect("the rank");
    assert_eq!(page.total, 60, "the scan's committed result");
    assert_eq!(ranked.report.files_seen, 60);
    assert!(
        session
            .take_read_log_for_tests()
            .contains(&ReadEvent::ServedByReader { generation: 1 })
    );
}

/// Runs `query`'s rank on another thread while this thread holds the
/// session's connection, and answers what came within `deadline`; the
/// connection is released on every way out before the rank's thread is
/// joined.
fn rank_while_the_writer_is_held(
    session: &VaultSession,
    query: &str,
    deadline: Duration,
) -> Option<Result<crate::switcher::SwitcherRankPage, VaultError>> {
    let cancel = CancelToken::new();
    let (answer_tx, answer_rx) = mpsc::channel();
    std::thread::scope(|scope| {
        let held = session.conn.lock().unwrap();
        let token = cancel.clone();
        scope.spawn(move || {
            let _ = answer_tx.send(session.switcher_rank_top_indexed(query, &[], 50, &token));
        });
        let answered = answer_rx.recv_timeout(deadline);
        drop(held);
        // A rank still waiting on the connection is cancelled, so its thread
        // ends and the scope can join it.
        cancel.cancel();
        answered.ok()
    })
}

/// CB-45b fact 3: a rank, then a save, then a rank while the session's
/// connection is held: the second sees the save, served by the read
/// connection the first opened, so each read ended its snapshot.
#[test]
fn a_rank_after_a_save_sees_the_save_while_the_writer_is_held() {
    let (_tmp, session) = scanned_vault(5);
    assert_eq!(rank(&session).unwrap().total, 5);
    session.save_text("saved.md", "# Saved\n", None).unwrap();
    session.take_read_log_for_tests();

    let answered = rank_while_the_writer_is_held(&session, "saved", ANSWER_DEADLINE)
        .expect("the rank answered while the session's connection was held")
        .expect("the rank");
    assert_eq!(answered.total, 1);
    assert_eq!(answered.rows[0].path, "saved.md");
    assert_eq!(
        session.take_read_log_for_tests(),
        [ReadEvent::ServedByReader { generation: 1 }]
    );
}

/// CB-45b fact 4: after a rank, a rank cancelled inside its statement and a
/// read cancelled between rows, the read connection is kept, outside any
/// transaction with nothing stepping, and a TRUNCATE checkpoint from the
/// session's connection is not busy and empties the log. The rank cancelled
/// inside its statement runs with the progress handler polling at every VM
/// step, so a statement run while it is still registered meets it at once.
/// The read cancelled between rows runs at the product interval, so its
/// statement steps its first row and the read's own check between rows
/// answers, with the statement mid-iteration (the diff red team's m1).
#[test]
fn every_rank_leaves_the_read_connection_idle_and_the_log_free() {
    let (_tmp, session) = scanned_vault(20);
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

    rank(&session).unwrap();
    held_free("after a rank");

    crate::session::directory_page::progress_interval_test_hook::set(Some(1));
    let cancel = CancelToken::new();
    let trip = cancel.clone();
    crate::session::directory_page::progress_test_hook::install(Box::new(move || trip.cancel()));
    let inside = session.switcher_rank_top_indexed("", &[], 50, &cancel);
    crate::session::directory_page::progress_test_hook::clear();
    assert!(matches!(inside, Err(VaultError::Cancelled)), "{inside:?}");
    held_free("after a rank cancelled inside its statement");

    crate::session::directory_page::progress_interval_test_hook::set(None);
    let cancel = CancelToken::new();
    let trip = cancel.clone();
    let stepped = Cell::new(0);
    let between = with_hook(
        move |point| {
            if point == read_seat_test_hook::Point::Read {
                trip.cancel();
            }
            None
        },
        || {
            session.read_indexed(&cancel, |conn| {
                let mut stmt = conn.prepare_cached("SELECT path FROM files ORDER BY path")?;
                let mut rows = stmt.query([])?;
                while rows.next()?.is_some() {
                    stepped.set(stepped.get() + 1);
                    cancel.check()?;
                }
                Ok(())
            })
        },
    );
    assert!(matches!(between, Err(VaultError::Cancelled)), "{between:?}");
    assert_eq!(
        stepped.get(),
        1,
        "the read stepped its first row, then its own check between rows answered"
    );
    held_free("after a read cancelled between rows");

    let log = session.take_read_log_for_tests();
    assert!(
        !log.iter()
            .any(|event| matches!(event, ReadEvent::Retired { .. })),
        "no rank retired the read connection: {log:?}"
    );
}

/// CB-45b fact 4, its last case: an end of the read transaction that answers
/// busy while the connection is still inside it retires the connection, so
/// its snapshot does not pin the log.
#[test]
fn a_failed_end_that_leaves_the_transaction_open_retires_the_read_connection() {
    let (_tmp, session) = scanned_vault(5);
    rank(&session).unwrap();
    session.take_read_log_for_tests();

    let answered = with_hook(
        |point| {
            (point == read_seat_test_hook::Point::End)
                .then(|| read_seat_test_hook::sqlite_error(rusqlite::ffi::SQLITE_BUSY))
        },
        || rank(&session),
    );

    assert_eq!(
        answered.unwrap().total,
        5,
        "the read's answer was already read"
    );
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::Retired { generation: 1 },
            ReadEvent::ServedByReader { generation: 1 },
        ]
    );
    assert_eq!(read_connection_is_idle(&session), None, "retired");
    let (busy, log, _) = truncate_checkpoint(&session);
    assert_eq!((busy, log), (0, 0), "the retired snapshot pins nothing");
}

/// CB-45b fact 5: a write sent through the read function is refused by
/// SQLite with the primary `SQLITE_READONLY`; the error passes through as
/// the read's own answer, the connection is kept, and nothing runs on the
/// session's connection, where the write would succeed. An extended
/// `SQLITE_READONLY` code describes the connection's state: it retires the
/// connection and the rank answers from the session's connection.
#[test]
fn the_read_connection_refuses_a_write_and_keeps_its_answer() {
    let (_tmp, session) = scanned_vault(5);
    assert_eq!(
        session.with_read_connection_for_tests(|conn| conn.is_readonly(rusqlite::MAIN_DB).unwrap()),
        Some(true)
    );
    session.take_read_log_for_tests();

    let written = session.read_indexed(&CancelToken::new(), |conn| {
        conn.execute_batch("CREATE TABLE cb45b_probe (x)")?;
        Ok(())
    });
    match written {
        Err(VaultError::Db(crate::db::DbError::Sqlite(rusqlite::Error::SqliteFailure(
            failure,
            _,
        )))) => {
            assert_eq!(
                failure.extended_code,
                rusqlite::ffi::SQLITE_READONLY,
                "{failure:?}"
            );
        }
        other => panic!("expected SQLITE_READONLY, got {other:?}"),
    }
    assert_eq!(
        session.take_read_log_for_tests(),
        [ReadEvent::ServedByReader { generation: 1 }]
    );
    let exists: bool = session
        .conn
        .lock()
        .unwrap()
        .query_row(
            "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE name = 'cb45b_probe')",
            [],
            |row| row.get(0),
        )
        .unwrap();
    assert!(!exists, "the write ran nowhere");

    let answered = with_hook(
        |point| {
            (point == read_seat_test_hook::Point::Read)
                .then(|| read_seat_test_hook::sqlite_error(rusqlite::ffi::SQLITE_READONLY_RECOVERY))
        },
        || rank(&session),
    );
    assert_eq!(answered.unwrap().total, 5);
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::Retired { generation: 1 },
            ReadEvent::ServedByMain(Fallback::ConnectionFailed),
        ]
    );
}

/// CB-45b fact 6, beside the connections fact: `db_cache_status` reports the
/// read connection once it has opened, and after a panic inside a read as
/// well; right after the panic, before any further read, a TRUNCATE
/// checkpoint is not busy, because the panic's unwind ended the read's
/// transaction.
#[test]
fn the_cache_status_reports_the_read_connection_and_a_panic_leaves_no_snapshot() {
    let (_tmp, session) = scanned_vault(5);
    assert!(session.db_cache_status().reader.is_none(), "not opened yet");
    rank(&session).unwrap();
    assert!(session.db_cache_status().reader.is_some());

    let panicked = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        session.read_indexed(&CancelToken::new(), |conn| -> Result<(), VaultError> {
            let _: i64 = conn.query_row("SELECT count(*) FROM files", [], |row| row.get(0))?;
            panic!("a read that panics inside its transaction");
        })
    }));
    assert!(panicked.is_err());
    let status = session.db_cache_status();
    assert!(status.reader.is_some(), "read through the seat's poison");
    let (busy, log, _) = truncate_checkpoint(&session);
    assert_eq!((busy, log), (0, 0), "the panic left no snapshot open");
}

/// CB-45b fact 7: a cache whose mode read does not answer `wal` gets no read
/// connection for the session: every rank answers from the session's
/// connection, and no later rank attempts an open. An error from the mode
/// read is a failed open instead, which a later rank tries again.
#[test]
fn a_cache_not_in_wal_gets_no_read_connection_and_an_error_is_tried_again() {
    let (_tmp, session) = scanned_vault(5);
    crate::db::reader_mode_test_hook::install(Box::new(|| Ok("delete".to_owned())));
    let first = rank(&session);
    let second = rank(&session);
    crate::db::reader_mode_test_hook::clear();
    assert_eq!(first.unwrap().total, 5);
    assert_eq!(second.unwrap().total, 5);
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::NoReadConnection,
            ReadEvent::ServedByMain(Fallback::NoReadConnection),
            ReadEvent::ServedByMain(Fallback::NoReadConnection),
        ]
    );
    session.step_read_clock_for_tests(PAST_THE_SPACING);
    rank(&session).unwrap();
    assert_eq!(
        session.take_read_log_for_tests(),
        [ReadEvent::ServedByMain(Fallback::NoReadConnection)],
        "never tried again"
    );

    let (_tmp, session) = scanned_vault(5);
    crate::db::reader_mode_test_hook::install(Box::new(|| {
        Err(read_seat_test_hook::sqlite_error(
            rusqlite::ffi::SQLITE_BUSY,
        ))
    }));
    rank(&session).unwrap();
    crate::db::reader_mode_test_hook::clear();
    rank(&session).unwrap();
    session.step_read_clock_for_tests(PAST_THE_SPACING);
    rank(&session).unwrap();
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::OpenFailed,
            ReadEvent::ServedByMain(Fallback::OpenFailed),
            ReadEvent::ServedByMain(Fallback::OpenSpacing),
            ReadEvent::Opened { generation: 1 },
            ReadEvent::ServedByReader { generation: 1 },
        ]
    );
}

/// CB-45b fact 8: a failed open costs one fallback and is tried again only
/// after a second; a SQLite error during a read retires the connection and
/// the next open takes a new generation; a cancellation keeps it.
#[test]
fn a_failed_open_or_read_falls_back_and_the_read_connection_comes_back() {
    let (_tmp, session) = scanned_vault(5);
    let failed = with_hook(
        |point| {
            (point == read_seat_test_hook::Point::Open)
                .then(|| read_seat_test_hook::sqlite_error(rusqlite::ffi::SQLITE_CANTOPEN))
        },
        || rank(&session),
    );
    assert_eq!(failed.unwrap().total, 5);
    rank(&session).unwrap();
    session.step_read_clock_for_tests(PAST_THE_SPACING);
    rank(&session).unwrap();
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::OpenFailed,
            ReadEvent::ServedByMain(Fallback::OpenFailed),
            ReadEvent::ServedByMain(Fallback::OpenSpacing),
            ReadEvent::Opened { generation: 1 },
            ReadEvent::ServedByReader { generation: 1 },
        ]
    );

    let errored = with_hook(
        |point| {
            (point == read_seat_test_hook::Point::Read)
                .then(|| read_seat_test_hook::sqlite_error(rusqlite::ffi::SQLITE_IOERR))
        },
        || rank(&session),
    );
    assert_eq!(errored.unwrap().total, 5);
    session.step_read_clock_for_tests(PAST_THE_SPACING);
    rank(&session).unwrap();
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::Retired { generation: 1 },
            ReadEvent::ServedByMain(Fallback::ConnectionFailed),
            ReadEvent::Opened { generation: 2 },
            ReadEvent::ServedByReader { generation: 2 },
        ]
    );

    let cancel = CancelToken::new();
    let trip = cancel.clone();
    // A small vault's statement ends inside the handler's usual interval.
    crate::session::directory_page::progress_interval_test_hook::set(Some(1));
    crate::session::directory_page::progress_test_hook::install(Box::new(move || trip.cancel()));
    let cancelled = session.switcher_rank_top_indexed("", &[], 50, &cancel);
    crate::session::directory_page::progress_test_hook::clear();
    crate::session::directory_page::progress_interval_test_hook::set(None);
    assert!(
        matches!(cancelled, Err(VaultError::Cancelled)),
        "{cancelled:?}"
    );
    rank(&session).unwrap();
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::ServedByReader { generation: 2 },
            ReadEvent::ServedByReader { generation: 2 },
        ],
        "a cancellation kept the read connection"
    );
}

/// 1955/7273898338.1: the read connection's recovery is not a warning. The
/// first failed open warns that reads use the session's connection; the
/// open that follows it logs at info. Of retirements in a row with no read
/// served between them, the first logs at warn and the rest at debug, so a
/// volume where the open succeeds and every read fails warns once, not once
/// a second while the reader types.
#[test]
fn the_read_connections_recovery_logs_at_info_and_retirements_in_a_row_warn_once() {
    let _guard = TEST_LOCK
        .lock()
        .unwrap_or_else(std::sync::PoisonError::into_inner);
    let buf = capture_buffer();
    log::set_max_level(log::LevelFilter::Debug);
    clear_this_thread(buf);
    let (_tmp, session) = scanned_vault(5);

    with_hook(
        |point| {
            (point == read_seat_test_hook::Point::Open)
                .then(|| read_seat_test_hook::sqlite_error(rusqlite::ffi::SQLITE_CANTOPEN))
        },
        || rank(&session),
    )
    .unwrap();
    session.step_read_clock_for_tests(PAST_THE_SPACING);
    rank(&session).unwrap();
    for _ in 0..3 {
        with_hook(
            |point| {
                (point == read_seat_test_hook::Point::Read)
                    .then(|| read_seat_test_hook::sqlite_error(rusqlite::ffi::SQLITE_IOERR))
            },
            || rank(&session),
        )
        .unwrap();
        session.step_read_clock_for_tests(PAST_THE_SPACING);
    }

    let records = drain_this_thread(buf);
    let levels = |needle: &str| -> Vec<log::Level> {
        records
            .iter()
            .filter(|record| record.message.contains(needle))
            .map(|record| record.level)
            .collect()
    };
    assert_eq!(levels("read connection is not open"), [log::Level::Warn]);
    assert_eq!(levels("read connection is open"), [log::Level::Info]);
    assert_eq!(
        levels("failed and was closed"),
        [log::Level::Warn, log::Level::Debug, log::Level::Debug]
    );
}

/// 1955/7273898338.1 (red team round 1, finding 2): a read the read
/// connection answers ends a run of retirements, so the next retirement
/// warns again. Release logs keep `warn` and above, so a run that ended
/// and a new failure stay visible there.
#[test]
fn a_retirement_after_an_answered_read_warns_again() {
    let _guard = TEST_LOCK
        .lock()
        .unwrap_or_else(std::sync::PoisonError::into_inner);
    let buf = capture_buffer();
    log::set_max_level(log::LevelFilter::Debug);
    clear_this_thread(buf);
    let (_tmp, session) = scanned_vault(5);
    let retire = |session: &VaultSession| {
        with_hook(
            |point| {
                (point == read_seat_test_hook::Point::Read)
                    .then(|| read_seat_test_hook::sqlite_error(rusqlite::ffi::SQLITE_IOERR))
            },
            || rank(session),
        )
        .unwrap();
        session.step_read_clock_for_tests(PAST_THE_SPACING);
    };

    retire(&session);
    session.take_read_log_for_tests();
    rank(&session).unwrap();
    let served = session.take_read_log_for_tests();
    assert!(
        served
            .iter()
            .any(|event| matches!(event, ReadEvent::ServedByReader { .. })),
        "premise: the read connection answered the rank between: {served:?}"
    );
    retire(&session);

    let records = drain_this_thread(buf);
    let levels: Vec<log::Level> = records
        .iter()
        .filter(|record| record.message.contains("failed and was closed"))
        .map(|record| record.level)
        .collect();
    assert_eq!(levels, [log::Level::Warn, log::Level::Warn]);
}

/// CB-45b fact 8: a busy answer costs one fallback, keeps the read
/// connection and does not hold the seat: while that rank waits for the
/// held session's connection, a second rank answers from the read
/// connection.
#[test]
fn a_busy_read_falls_back_without_holding_the_seat() {
    let (_tmp, session) = scanned_vault(5);
    rank(&session).unwrap();
    session.take_read_log_for_tests();

    let (busy_tx, busy_rx) = mpsc::channel();
    let (second_tx, second_rx) = mpsc::channel();
    std::thread::scope(|scope| {
        let held = session.conn.lock().unwrap();
        let busy_cancel = CancelToken::new();
        let token = busy_cancel.clone();
        let session = &session;
        scope.spawn(move || {
            let answer = with_hook(
                |point| {
                    (point == read_seat_test_hook::Point::Read)
                        .then(|| read_seat_test_hook::sqlite_error(rusqlite::ffi::SQLITE_BUSY))
                },
                || session.switcher_rank_top_indexed("", &[], 50, &token),
            );
            let _ = busy_tx.send(answer);
        });
        // The busy rank reaches its wait for the held connection.
        let waited = Instant::now();
        while !session
            .read_log
            .lock()
            .unwrap()
            .contains(&ReadEvent::ServedByMain(Fallback::Busy))
        {
            assert!(
                waited.elapsed() < Duration::from_secs(10),
                "the busy rank never fell back"
            );
            std::thread::sleep(Duration::from_millis(5));
        }
        scope.spawn(move || {
            let _ = second_tx.send(rank(session));
        });
        let second = second_rx.recv_timeout(ANSWER_DEADLINE);
        drop(held);
        busy_cancel.cancel();
        let second = second
            .expect("a second rank answered while the busy one waited for the held connection")
            .unwrap();
        assert_eq!(second.total, 5);
        let _ = busy_rx.recv_timeout(Duration::from_secs(10));
    });
    let log = session.take_read_log_for_tests();
    assert!(
        log.contains(&ReadEvent::ServedByReader { generation: 1 }),
        "{log:?}"
    );
    assert!(
        !log.iter()
            .any(|event| matches!(event, ReadEvent::Retired { .. })),
        "a busy answer kept the read connection: {log:?}"
    );
}

/// CB-45b fact 8: a panic inside a read poisons the seat; the next read
/// retires the connection and clears the poison, the next one the spacing
/// allows opens a new generation, and the one after it is served by that
/// same generation, so the poison did not stay.
#[test]
fn a_poisoned_seat_recovers_once() {
    let (_tmp, session) = scanned_vault(5);
    rank(&session).unwrap();
    let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
        session.read_indexed(&CancelToken::new(), |_| -> Result<(), VaultError> {
            panic!("a read that panics");
        })
    }));
    session.take_read_log_for_tests();

    assert_eq!(rank(&session).unwrap().total, 5);
    session.step_read_clock_for_tests(PAST_THE_SPACING);
    assert_eq!(rank(&session).unwrap().total, 5);
    assert_eq!(rank(&session).unwrap().total, 5);
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::Retired { generation: 1 },
            ReadEvent::ServedByMain(Fallback::OpenSpacing),
            ReadEvent::Opened { generation: 2 },
            ReadEvent::ServedByReader { generation: 2 },
            ReadEvent::ServedByReader { generation: 2 },
        ]
    );
}

/// CB-45b fact 8: an open held past the seat's bound makes a second rank
/// fall back and answer from the session's connection while the first still
/// waits on its open.
#[test]
fn a_held_open_sends_a_second_rank_to_the_session_connection() {
    let (_tmp, session) = scanned_vault(5);
    let (opening_tx, opening_rx) = mpsc::channel::<()>();
    let (release_tx, release_rx) = mpsc::channel::<()>();
    let (first_tx, first_rx) = mpsc::channel();
    let (second_tx, second_rx) = mpsc::channel();
    std::thread::scope(|scope| {
        let session = &session;
        scope.spawn(move || {
            let answer = with_hook(
                move |point| {
                    if point == read_seat_test_hook::Point::Open {
                        let _ = opening_tx.send(());
                        let _ = release_rx.recv_timeout(Duration::from_secs(30));
                    }
                    None
                },
                || rank(session),
            );
            let _ = first_tx.send(answer);
        });
        opening_rx
            .recv_timeout(Duration::from_secs(10))
            .expect("the first rank began its open");
        let started = Instant::now();
        scope.spawn(move || {
            let _ = second_tx.send(rank(session));
        });
        let second = second_rx.recv_timeout(ANSWER_DEADLINE);
        let waited = started.elapsed();
        drop(release_tx);
        let second = second
            .expect("the second rank answered while the first held its open")
            .unwrap();
        assert_eq!(second.total, 5);
        assert!(
            waited >= Duration::from_millis(250),
            "it waited out the seat's bound: {waited:?}"
        );
        assert!(
            first_rx
                .recv_timeout(Duration::from_secs(10))
                .unwrap()
                .is_ok()
        );
    });
    let log = session.take_read_log_for_tests();
    assert!(
        log.contains(&ReadEvent::ServedByMain(Fallback::SeatBusy)),
        "{log:?}"
    );
    assert!(
        log.contains(&ReadEvent::ServedByReader { generation: 1 }),
        "{log:?}"
    );
}

/// CB-45b fact 9: a rank waiting for the seat returns `Cancelled` within
/// [`CANCELLED_ANSWER_BOUND`] of its token (the session's connection is held too, so the
/// seat's bound cannot answer for it). The token is cancelled only once the
/// rank has logged its wait for the seat, and the log holds that wait alone:
/// the rank was cancelled in the seat's wait, before either connection
/// served it (a rank sent to the session's connection logs that first; the
/// diff red team's m2). This thread sleeps past the seat's 250 ms bound
/// before it cancels, as a descheduled test thread would, and the rank's
/// thread lengthens the bound through the timing seam, so only a missing
/// cancellation can send the rank on (1955/7273898338.3).
#[test]
fn a_rank_waiting_for_the_seat_is_cancelled_within_its_bound() {
    let (_tmp, session) = scanned_vault(5);
    rank(&session).unwrap();
    session.take_read_log_for_tests();
    let cancel = CancelToken::new();
    let (answer_tx, answer_rx) = mpsc::channel();
    let (answered, log) = std::thread::scope(|scope| {
        let seat = session.hold_read_seat_for_tests();
        let conn = session.conn.lock().unwrap();
        let token = cancel.clone();
        let session = &session;
        scope.spawn(move || {
            read_seat_timing_test_hook::set_seat_wait_bound(Some(Duration::from_secs(30)));
            let _ = answer_tx.send(session.switcher_rank_top_indexed("", &[], 50, &token));
        });
        let mut log = Vec::new();
        let started = Instant::now();
        while !log.contains(&ReadEvent::WaitingForSeat) && started.elapsed() < ANSWER_DEADLINE {
            log.extend(session.take_read_log_for_tests());
            std::thread::sleep(Duration::from_millis(2));
        }
        std::thread::sleep(DESCHEDULED);
        cancel.cancel();
        let answered = answer_rx.recv_timeout(CANCELLED_ANSWER_BOUND);
        drop(conn);
        drop(seat);
        log.extend(session.take_read_log_for_tests());
        (answered, log)
    });
    assert!(
        matches!(answered, Ok(Err(VaultError::Cancelled))),
        "{:?}",
        answered.map(|answer| answer.map(|page| page.total))
    );
    assert_eq!(
        log,
        [ReadEvent::WaitingForSeat],
        "the rank waited on the seat, was cancelled there, and neither connection served it"
    );
}

/// How many of the back-to-back reader's reads take the seat after its held
/// read is released before it stops, when the waiting read has not
/// answered: enough to tell a waiting read served at the hand-over from one
/// served only once the other thread stops.
const READS_PAST_THE_START: usize = 50;

/// The longest the back-to-back reader reads, whatever happens.
const BACK_TO_BACK_CAP: Duration = Duration::from_secs(10);

/// How long each of the back-to-back reader's reads holds the seat.
const HELD_PER_READ: Duration = Duration::from_millis(10);

/// #2186: an ordinary read that waits for the seat while another thread
/// reads through it back to back takes the seat at the next hand-over, on
/// the read connection: once the other thread's read in flight lets the
/// seat go, none of that thread's later reads takes the seat before the
/// waiting read. Both threads lengthen their bounds through the timing
/// seam, so a fallback at 250 ms answers for neither (1955/7273898338.3).
#[test]
fn a_read_waiting_for_the_seat_is_not_starved_by_a_thread_reading_back_to_back() {
    let (_tmp, session) = scanned_vault(5);
    rank(&session).unwrap();
    let waited = waiting_read_beside_a_back_to_back_reader(&session, None);
    assert!(
        matches!(waited.source, ReadSource::Reader { .. }),
        "the read connection served the waiting read: {:?}",
        waited.source
    );
    assert_eq!(
        waited.passed_by, 0,
        "the other thread's reads that took the seat ahead of the waiting read"
    );
    assert!(
        waited.still_reading,
        "the waiting read was served only once the other thread stopped reading"
    );
}

/// #2186: a page continuation pinned to the read connection, which waits
/// for the seat with no bound, takes the seat at the next hand-over while
/// another thread reads through it back to back, as the ordinary read does.
#[test]
fn a_pinned_continuation_is_not_starved_by_a_thread_reading_back_to_back() {
    let (_tmp, session) = scanned_vault(5);
    rank(&session).unwrap();
    let issued_by = ReadSource::Reader { generation: 1 };
    let pinned = Some((
        issued_by,
        crate::session::directory_page::stale_tag_tree_cursor_error as fn() -> VaultError,
    ));
    let waited = waiting_read_beside_a_back_to_back_reader(&session, pinned);
    assert_eq!(
        waited.source, issued_by,
        "the read connection that issued it served it"
    );
    assert_eq!(
        waited.passed_by, 0,
        "the other thread's reads that took the seat ahead of the pinned continuation"
    );
    assert!(
        waited.still_reading,
        "the pinned continuation was served only once the other thread stopped reading"
    );
}

/// What the waiting read of [`waiting_read_beside_a_back_to_back_reader`]
/// came to.
struct WaitedBesideABackToBackReader {
    /// The source that served it.
    source: ReadSource,
    /// How many of the other thread's reads took the seat after its held
    /// read let the seat go and before the waiting read ran.
    passed_by: usize,
    /// Whether the other thread was still reading when it ran.
    still_reading: bool,
}

/// Cancels its token when dropped, so a waiting read is cancelled on every
/// way out of the scope it guards, a failed `expect` included, and the
/// scope can join it.
struct CancelOnDrop(CancelToken);

impl Drop for CancelOnDrop {
    fn drop(&mut self) {
        self.0.cancel();
    }
}

/// Runs reads through the seat back to back on one thread. Its first read
/// holds the seat until this thread releases it; each later one holds it
/// for [`HELD_PER_READ`]. While the first read holds the seat, a second
/// thread issues one read, pinned as `pinned`. Once that read has logged
/// its wait for the seat, so it is in the line, this thread notes how many
/// of the first thread's reads have taken the seat and releases the held
/// read. The first thread stops when the second read answers, when
/// [`READS_PAST_THE_START`] of its reads have taken the seat since the
/// release, or after [`BACK_TO_BACK_CAP`]. Both threads lengthen their
/// bounds to 30 s. Every wait is bounded: the held read is released when
/// this thread drops its sender, on every way out, or after 30 s, and the
/// second read's token is cancelled when this thread stops waiting for it,
/// so a line that never hands over fails here instead of hanging the run.
fn waiting_read_beside_a_back_to_back_reader(
    session: &VaultSession,
    pinned: crate::session::read_seat::Pinned,
) -> WaitedBesideABackToBackReader {
    session.take_read_log_for_tests();
    let reading = AtomicBool::new(true);
    let served = AtomicBool::new(false);
    // The back-to-back reader's reads that have taken the seat, counted
    // inside each read.
    let took_the_seat = AtomicUsize::new(0);
    // The count when the held read was released; `usize::MAX` until then.
    let start = AtomicUsize::new(usize::MAX);
    let cancel = CancelToken::new();
    let (holding_tx, holding_rx) = mpsc::channel::<()>();
    let (release_tx, release_rx) = mpsc::channel::<()>();
    let (answer_tx, answer_rx) = mpsc::channel();
    let answered = std::thread::scope(|scope| {
        let (reading, served, took_the_seat, start) = (&reading, &served, &took_the_seat, &start);
        let release = release_tx;
        let _cancel_on_drop = CancelOnDrop(cancel.clone());
        scope.spawn(move || {
            read_seat_timing_test_hook::set_seat_wait_bound(Some(Duration::from_secs(30)));
            let started = Instant::now();
            let mut held = Some((holding_tx, release_rx));
            loop {
                let from = start.load(Ordering::SeqCst);
                if served.load(Ordering::SeqCst)
                    || (from != usize::MAX
                        && took_the_seat.load(Ordering::SeqCst) >= from + READS_PAST_THE_START)
                    || started.elapsed() >= BACK_TO_BACK_CAP
                {
                    break;
                }
                let hold = held.take();
                session
                    .read_indexed(&CancelToken::new(), |conn| {
                        took_the_seat.fetch_add(1, Ordering::SeqCst);
                        let _: i64 =
                            conn.query_row("SELECT count(*) FROM files", [], |row| row.get(0))?;
                        match &hold {
                            Some((holding, release)) => {
                                let _ = holding.send(());
                                // Released when the test thread sends or
                                // drops its sender, or after 30 s.
                                let _ = release.recv_timeout(Duration::from_secs(30));
                            }
                            None => std::thread::sleep(HELD_PER_READ),
                        }
                        Ok(())
                    })
                    .expect("a back-to-back read");
            }
            reading.store(false, Ordering::SeqCst);
        });
        holding_rx
            .recv_timeout(Duration::from_secs(10))
            .expect("the back-to-back reader holds the seat");
        let token = cancel.clone();
        scope.spawn(move || {
            read_seat_timing_test_hook::set_seat_wait_bound(Some(Duration::from_secs(30)));
            let answer = session.read_indexed_from(&token, pinned, |conn, source| {
                let _: i64 = conn.query_row("SELECT count(*) FROM files", [], |row| row.get(0))?;
                Ok(WaitedBesideABackToBackReader {
                    source,
                    passed_by: took_the_seat.load(Ordering::SeqCst) - start.load(Ordering::SeqCst),
                    still_reading: reading.load(Ordering::SeqCst),
                })
            });
            served.store(true, Ordering::SeqCst);
            let _ = answer_tx.send(answer);
        });
        // The second read is in the line once it has logged its wait: the
        // held read keeps the seat, and nothing else logs a wait before the
        // release.
        let queued = Instant::now();
        while !session.read_log_has_for_tests(ReadEvent::WaitingForSeat) {
            assert!(
                queued.elapsed() < Duration::from_secs(10),
                "the waiting read never logged its wait for the seat"
            );
            std::thread::sleep(Duration::from_millis(2));
        }
        start.store(took_the_seat.load(Ordering::SeqCst), Ordering::SeqCst);
        drop(release);
        // The guard cancels a read still waiting when the scope's closure
        // ends, so the scope can join it.
        answer_rx.recv_timeout(Duration::from_secs(60))
    });
    answered
        .expect("the waiting read answered within 60 s")
        .expect("the waiting read")
}

/// #2186: a read that leaves the seat's line, cancelled while it waits,
/// passes its turn on, whether the turn was its own or still ahead of it.
/// With the seat held, three reads join the line in order; the second is
/// cancelled, then the first, and once the seat is let go the read
/// connection serves the third. Each read's thread lengthens its bound
/// through the timing seam, so none leaves the line at 250 ms.
#[test]
fn reads_cancelled_in_the_seats_line_pass_their_turn_on() {
    let (_tmp, session) = scanned_vault(5);
    rank(&session).unwrap();
    session.take_read_log_for_tests();
    let tokens = [CancelToken::new(), CancelToken::new(), CancelToken::new()];
    let (answer_tx, answer_rx) = mpsc::channel();
    let (joined, second, first, third) = std::thread::scope(|scope| {
        let session = &session;
        let seat = session.hold_read_seat_for_tests();
        let mut log = Vec::new();
        let waits = |log: &[ReadEvent]| {
            log.iter()
                .filter(|event| **event == ReadEvent::WaitingForSeat)
                .count()
        };
        for (index, token) in tokens.iter().enumerate() {
            let token = token.clone();
            let answer_tx = answer_tx.clone();
            scope.spawn(move || {
                read_seat_timing_test_hook::set_seat_wait_bound(Some(Duration::from_secs(30)));
                let answer = session.read_indexed_from(&token, None, |_, source| Ok(source));
                let _ = answer_tx.send((index, answer));
            });
            // Each read joins the line before the next one starts.
            let started = Instant::now();
            while waits(&log) <= index && started.elapsed() < Duration::from_secs(10) {
                log.extend(session.take_read_log_for_tests());
                std::thread::sleep(Duration::from_millis(2));
            }
        }
        let joined = waits(&log);
        tokens[1].cancel();
        let second = answer_rx.recv_timeout(CANCELLED_ANSWER_BOUND);
        tokens[0].cancel();
        let first = answer_rx.recv_timeout(CANCELLED_ANSWER_BOUND);
        drop(seat);
        let third = answer_rx.recv_timeout(ANSWER_DEADLINE);
        // A read still waiting is cancelled, so the scope can join it.
        tokens[2].cancel();
        (joined, second, first, third)
    });
    assert_eq!(joined, 3, "premise: three reads waited for the held seat");
    assert!(
        matches!(second, Ok((1, Err(VaultError::Cancelled)))),
        "the second read was cancelled in the line: {second:?}"
    );
    assert!(
        matches!(first, Ok((0, Err(VaultError::Cancelled)))),
        "the first read was cancelled in the line: {first:?}"
    );
    assert!(
        matches!(third, Ok((2, Ok(ReadSource::Reader { .. })))),
        "the read connection served the third read once the seat was let go: {third:?}"
    );
}

/// What a cancelled rank answered, what the log held, and how long its open
/// of the read connection took (see [`rank_cancelled_once_it_logs`]).
type CancelledRank = (
    Result<Result<crate::switcher::SwitcherRankPage, VaultError>, mpsc::RecvTimeoutError>,
    Vec<ReadEvent>,
    Option<Duration>,
);

/// Runs a rank on another thread while this thread holds the session's
/// connection. Once the rank has logged `reached`, or after `wait_for`, this
/// thread sleeps `descheduled` and cancels the rank's token. Answers what
/// the rank answered within [`CANCELLED_ANSWER_BOUND`] of the cancel, what
/// the log held, and how long the rank's open of the read connection took,
/// measured on the rank's thread, if it opened one (1955/7273898338.3).
fn rank_cancelled_once_it_logs(
    session: &VaultSession,
    reached: ReadEvent,
    wait_for: Duration,
    descheduled: Duration,
    hold: impl FnOnce(&rusqlite::Connection),
    release: impl FnOnce(&rusqlite::Connection),
) -> CancelledRank {
    let cancel = CancelToken::new();
    let (answer_tx, answer_rx) = mpsc::channel();
    let (open_tx, open_rx) = mpsc::channel();
    let (answered, log) = std::thread::scope(|scope| {
        let held = session.conn.lock().unwrap();
        hold(&held);
        let token = cancel.clone();
        let started = Instant::now();
        scope.spawn(move || {
            let answer = session.switcher_rank_top_indexed("", &[], 50, &token);
            let _ = open_tx.send(read_seat_timing_test_hook::take_last_open());
            let _ = answer_tx.send(answer);
        });
        let mut log = Vec::new();
        while !log.contains(&reached) && started.elapsed() < wait_for {
            log.extend(session.take_read_log_for_tests());
            std::thread::sleep(Duration::from_millis(2));
        }
        std::thread::sleep(descheduled);
        cancel.cancel();
        let answered = answer_rx.recv_timeout(CANCELLED_ANSWER_BOUND);
        release(&held);
        drop(held);
        (answered, log)
    });
    // The scope joined the rank's thread, so its open's timing has been
    // sent even when the cancellation failed and the rank answered late.
    let open_took = open_rx.try_recv().ok().flatten();
    (answered, log, open_took)
}

/// CB-45b fact 9, its second part: a rank that waits for the session's
/// connection returns `Cancelled` within [`CANCELLED_ANSWER_BOUND`] of its token. The token is
/// cancelled only once the rank has logged that it runs on the session's
/// connection, which it logs before it waits for it, so a rank that starts
/// late still meets the wait (Codex round 1).
#[test]
fn a_rank_waiting_for_the_writer_is_cancelled_within_its_bound() {
    let (_tmp, session) = scanned_vault(5);
    session.disable_read_connection_for_tests();
    session.take_read_log_for_tests();

    let waiting = ReadEvent::ServedByMain(Fallback::NoReadConnection);
    let (answered, log, _) = rank_cancelled_once_it_logs(
        &session,
        waiting,
        ANSWER_DEADLINE,
        Duration::ZERO,
        |_| {},
        |_| {},
    );
    assert_eq!(
        log,
        [waiting],
        "the rank reached its wait for the session's connection"
    );
    assert!(
        matches!(answered, Ok(Err(VaultError::Cancelled))),
        "{:?}",
        answered.map(|answer| answer.map(|page| page.total))
    );
}

/// CB-45b (Codex round 1): the first open on a cache that is not in WAL,
/// while the session's connection holds it locked, gives up within the read
/// connection's 250 ms busy timeout, not rusqlite's five-second default:
/// the open sets its timeout before any pragma that reads the schema. The
/// rank then waits for the session's connection, cancellable. The open is
/// timed on the rank's thread, so this thread, which sleeps past the
/// deadline before it cancels as a descheduled one would, cannot stretch it
/// (1955/7273898338.3).
#[test]
fn a_first_open_on_a_locked_cache_gives_up_within_the_read_connections_busy_timeout() {
    let (_tmp, session) = scanned_vault(5);
    let mode: String = session
        .conn
        .lock()
        .unwrap()
        .pragma_update_and_check(None, "journal_mode", "DELETE", |row| row.get(0))
        .unwrap();
    assert!(
        mode.eq_ignore_ascii_case("delete"),
        "the cache left WAL: {mode}"
    );
    session.take_read_log_for_tests();

    let fell_back = ReadEvent::ServedByMain(Fallback::OpenFailed);
    let (answered, log, open_took) = rank_cancelled_once_it_logs(
        &session,
        fell_back,
        Duration::from_secs(10),
        ANSWER_DEADLINE,
        |held| held.execute_batch("BEGIN EXCLUSIVE").unwrap(),
        |held| held.execute_batch("ROLLBACK").unwrap(),
    );
    assert_eq!(log, [ReadEvent::OpenFailed, fell_back]);
    assert!(
        matches!(answered, Ok(Err(VaultError::Cancelled))),
        "{:?}",
        answered.map(|answer| answer.map(|page| page.total))
    );
    let open_took = open_took.expect("the rank opened the read connection");
    assert!(
        open_took < ANSWER_DEADLINE,
        "the open gave up after {open_took:?}"
    );
}

/// CB-45b fact 9, its third part: a rank that fell back to the session's
/// connection is cancelled inside its statement, and leaves that connection
/// outside any transaction.
#[test]
fn a_fallback_rank_is_cancelled_inside_its_statement_and_leaves_no_transaction() {
    let (_tmp, session) = scanned_vault(20);
    session.disable_read_connection_for_tests();
    let cancel = CancelToken::new();
    let trip = cancel.clone();
    // A small vault's statement ends inside the handler's usual interval.
    crate::session::directory_page::progress_interval_test_hook::set(Some(1));
    crate::session::directory_page::progress_test_hook::install(Box::new(move || trip.cancel()));
    let cancelled = session.switcher_rank_top_indexed("", &[], 50, &cancel);
    crate::session::directory_page::progress_test_hook::clear();
    crate::session::directory_page::progress_interval_test_hook::set(None);
    assert!(
        matches!(cancelled, Err(VaultError::Cancelled)),
        "{cancelled:?}"
    );
    assert!(session.conn.lock().unwrap().is_autocommit());
    assert!(session.save_text("after.md", "# After\n", None).is_ok());
}

/// CB-45b fact 10: a session that ranked, its compactor never having opened
/// a connection, leaves no `-wal` and no `-shm` once it is dropped: the read
/// connection, which cannot checkpoint, closes before the session's.
#[test]
fn a_dropped_session_that_ranked_leaves_no_wal() {
    let (tmp, session) = scanned_vault(5);
    rank(&session).unwrap();
    assert!(session.db_cache_status().reader.is_some());
    assert!(session.db_cache_status().worker.is_none());
    let wal = tmp.path().join(".slate").join("cache.sqlite-wal");
    let shm = tmp.path().join(".slate").join("cache.sqlite-shm");
    assert!(wal.exists() && shm.exists(), "premise: the cache is in WAL");

    drop(session);

    assert!(!wal.exists(), "the -wal was left behind");
    assert!(!shm.exists(), "the -shm was left behind");
}

/// CB-45b fact 11: on unix, after the vault's folder is renamed, the first
/// rank still opens the read connection, through the held `.slate`.
#[cfg(unix)]
#[test]
fn a_renamed_vault_still_opens_its_read_connection() {
    let tmp = tempfile::tempdir().unwrap();
    let root = tmp.path().join("vault");
    std::fs::create_dir(&root).unwrap();
    for index in 0..5 {
        std::fs::write(root.join(format!("note{index}.md")), note(index)).unwrap();
    }
    let session = VaultSession::from_filesystem(root.clone()).unwrap();
    session.scan_initial(&CancelToken::new()).unwrap();
    std::fs::rename(&root, tmp.path().join("moved")).unwrap();

    assert_eq!(rank(&session).unwrap().total, 5);
    assert_eq!(
        session.take_read_log_for_tests(),
        [
            ReadEvent::Opened { generation: 1 },
            ReadEvent::ServedByReader { generation: 1 },
        ]
    );
}
