// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Plan 47 CB-45b (#1718; CB-45's design, `docs/plans/47_windows_core_closeout/
//! specs/cb45_reads_do_not_wait_behind_a_scan.md`, §1 to §4): the read seat.
//!
//! A session serves its writes, and until this chunk every read, through one
//! connection behind one mutex, and a scan holds that mutex from its first
//! step to its last. A read on the read seat runs on a second connection to
//! the same cache, opened read-only in WAL mode, so it does not wait behind
//! a scan or a write: it sees the index as of the last commit.
//!
//! Every product read on the seat goes through [`VaultSession::read_indexed`]
//! or its sibling [`VaultSession::read_indexed_from`] (CB-45c), which hold two
//! rules:
//! - the read connection has no transaction open and no statement in
//!   progress when it returns, on every way out (a snapshot left open stops
//!   every checkpoint and grows `-wal`);
//! - the seat and the session's connection are never held together.
//!
//! Reads take the seat in the order they began to wait for it (plan 47
//! CB-46, #2186): see [`SeatLine`].

use super::{CancelToken, VaultError, VaultSession, db, directory_page};
use rusqlite::Connection;
use std::sync::{Condvar, Mutex, MutexGuard, PoisonError, TryLockError};
use std::time::{Duration, Instant};

/// The longest a read waits for the seat before it runs on the session's
/// connection (the design §4 step 2): the read connection's busy timeout.
const SEAT_WAIT_BOUND: Duration = Duration::from_millis(250);

/// The seat's wait bound: [`SEAT_WAIT_BOUND`], or a fact's on its thread
/// (plan 47 CB-46, 1955/7273898338.3).
fn seat_wait_bound() -> Duration {
    #[cfg(test)]
    if let Some(bound) = read_seat_timing_test_hook::seat_wait_bound() {
        return bound;
    }
    SEAT_WAIT_BOUND
}

/// How long after a failed open, or a retirement, the next open waits.
const REOPEN_SPACING: Duration = Duration::from_secs(1);

/// The slice a cancellable wait polls its token and the mutex at, as
/// `lock_cancellable`'s does. A read waiting for the seat is woken sooner
/// when the seat's line moves or the seat is let go (#2186).
const WAIT_SLICE: Duration = Duration::from_millis(20);

/// The session's read connection, or why there is none (the design §1, §3).
pub(super) struct ReadSeat {
    state: SeatState,
    /// The generation the last open took; each open takes the next, so a
    /// value read on one open of the read connection can never be taken
    /// for one read on another (the design §3).
    generation: u64,
    /// What the seat last logged: working or not. Each change of state logs
    /// once (the design §3, the #507 rule: no path).
    logged_working: Option<bool>,
    /// Whether a retirement has logged at warn since a read on the read
    /// connection last answered rows. The retirements after it log at debug
    /// (plan 47 CB-46, 1955/7273898338.1), so a volume where the open
    /// succeeds and every read fails warns once, not once a second.
    warned_retirement: bool,
}

enum SeatState {
    /// Not opened yet: the first read that asks opens it.
    Unopened,
    /// Open, with the generation this open took.
    Open { conn: Connection, generation: u64 },
    /// The last open failed, or the connection was retired, at `at`; the
    /// next open waits until a second has passed.
    Retired { at: Instant },
    /// This session has no read connection: the cache does not answer
    /// `wal`, or the connection did not answer read-only.
    Never,
}

/// Why a read ran on the session's connection.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum Fallback {
    /// The session has no read connection.
    NoReadConnection,
    /// The open was refused or failed just now.
    OpenFailed,
    /// An open failed, or the connection was retired, less than a second
    /// ago.
    OpenSpacing,
    /// The seat was not free within its bound.
    SeatBusy,
    /// SQLite answered busy or locked on the read connection.
    Busy,
    /// SQLite failed the read on the read connection; it was retired.
    ConnectionFailed,
    /// Plan 47 CB-45c (Call J (b)): a continuation the session's connection
    /// issued; it runs there without taking the seat.
    IssuedByMain,
}

/// Plan 47 CB-45c (#1718): the connection that ran a read, and for the read
/// connection the open that ran it, so a page's snapshot names them.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum ReadSource {
    Main,
    Reader { generation: u64 },
}

/// Plan 47 CB-45c: a continuation's source, and the refusal it answers when
/// another source would run the read.
pub(super) type Pinned = Option<(ReadSource, fn() -> VaultError)>;

/// Test seam (CB-45b): what each read on the seat did, in order.
#[cfg(test)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum ReadEvent {
    /// A read found the seat taken, or another read's turn ahead of its
    /// own, and began its wait for the seat (once a wait).
    WaitingForSeat,
    Opened {
        generation: u64,
    },
    OpenFailed,
    NoReadConnection,
    Retired {
        generation: u64,
    },
    ServedByReader {
        generation: u64,
    },
    ServedByMain(Fallback),
}

impl ReadSeat {
    pub(super) fn unopened() -> Self {
        Self {
            state: SeatState::Unopened,
            generation: 0,
            // A session starts as working, so its first open logs nothing;
            // the first failure does.
            logged_working: Some(true),
            warned_retirement: false,
        }
    }

    /// The open read connection, if there is one.
    pub(super) fn connection(&self) -> Option<&Connection> {
        match &self.state {
            SeatState::Open { conn, .. } => Some(conn),
            _ => None,
        }
    }

    /// Closes the read connection, if open, and spaces the next open.
    fn retire(&mut self, at: Instant) -> Option<u64> {
        let retired = match &self.state {
            SeatState::Open { generation, .. } => Some(*generation),
            _ => None,
        };
        if !matches!(self.state, SeatState::Never) {
            self.state = SeatState::Retired { at };
        }
        retired
    }

    fn log_working(&mut self, working: bool) {
        if self.logged_working == Some(working) {
            return;
        }
        self.logged_working = Some(working);
        if working {
            // A recovery, not a warning (plan 47 CB-46, 1955/7273898338.1).
            log::info!("the session's read connection is open; reads use it");
        } else {
            log::warn!(
                "the session's read connection is not open; reads use the session's connection"
            );
        }
    }

    /// Logs a retirement of open `generation`: at warn the first time since
    /// a read on the read connection last answered rows, at debug after it.
    fn log_retirement(&mut self, generation: u64) {
        if self.warned_retirement {
            log::debug!("the session's read connection (open {generation}) failed and was closed");
        } else {
            self.warned_retirement = true;
            log::warn!("the session's read connection (open {generation}) failed and was closed");
        }
    }
}

/// A failed open, as the debug log says it: SQLite's extended code, never
/// rusqlite's message, which can carry the path SQLite was given.
fn open_failure(error: &rusqlite::Error) -> String {
    match error {
        rusqlite::Error::SqliteFailure(failure, _) => {
            format!("SQLite code {}", failure.extended_code)
        }
        _ => "an error that is not a SQLite answer".to_owned(),
    }
}

/// Plan 47 CB-45c (Call F (a)): the identity the session keeps of the file
/// its connection opened, as `db::open_database_identified` reported it. A
/// test hook at `Identity` stands in for an open that reported none (the
/// diff red team's F5), or acts just after the open (Codex round 1).
#[cfg(all(
    any(target_os = "macos", target_os = "linux"),
    target_pointer_width = "64"
))]
pub(super) fn identity_at_open(opened: Option<db::FileIdentity>) -> Option<db::FileIdentity> {
    #[cfg(test)]
    if read_seat_test_hook::fire(read_seat_test_hook::Point::Identity).is_some() {
        return None;
    }
    opened
}

/// Plan 47 CB-46 (#2186): the order in which reads take the read seat. A
/// read joins the line before it tries the seat, and tries it only when
/// every read that joined before it has taken the seat or left the line.
/// So a thread that reads back to back, which takes the seat again the
/// moment it lets it go, waits behind a read that was already waiting
/// instead of keeping the seat from it. Kept beside the seat, not inside
/// it: a read must see the line without holding the seat. A waiting read
/// sleeps on `moved` for at most a slice, and is woken when the turn passes
/// or a read lets the seat go, so a change of reader leaves the seat idle
/// only as long as a thread takes to wake. `db_cache_status` and the test
/// seams take the seat's mutex outside the line; a read waiting behind them
/// sees the seat free at the end of its slice.
#[derive(Default)]
pub(super) struct SeatLine {
    line: Mutex<Line>,
    moved: Condvar,
}

#[derive(Default)]
struct Line {
    /// The place the next read to join is given.
    next: u64,
    /// The place whose read may take the seat now.
    serving: u64,
    /// Places whose reads left the line before their turn came.
    left: Vec<u64>,
    /// How many times a read that took the seat through the line let it go,
    /// so a release that lands between a failed try and the wait after it
    /// is seen, not slept through.
    releases: u64,
}

/// What a waiting read last saw of the line.
#[derive(Clone, Copy, PartialEq, Eq)]
struct Look {
    turn: bool,
    releases: u64,
}

impl Line {
    /// Passes the turn on from `place`: to the next place still in the line
    /// when `place` has the turn, or, when it has not, by marking `place` to
    /// be passed over once the turn reaches it.
    fn pass(&mut self, place: u64) {
        if place != self.serving {
            self.left.push(place);
            return;
        }
        self.serving += 1;
        while let Some(index) = self.left.iter().position(|&gone| gone == self.serving) {
            self.left.swap_remove(index);
            self.serving += 1;
        }
    }

    fn look(&self, place: u64) -> Look {
        Look {
            turn: self.serving == place,
            releases: self.releases,
        }
    }
}

impl SeatLine {
    /// The line's counters. Nothing that panics runs while they are held,
    /// so a poisoned lock still holds them whole.
    fn line(&self) -> MutexGuard<'_, Line> {
        self.line.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// A place at the line's end, and what it sees there.
    fn join(&self) -> (Place<'_>, Look) {
        let mut line = self.line();
        let place = line.next;
        line.next += 1;
        (Place { line: self, place }, line.look(place))
    }

    /// The seat, taken through the line.
    fn holding<'a>(&'a self, seat: MutexGuard<'a, ReadSeat>) -> SeatGuard<'a> {
        SeatGuard {
            seat: Some(seat),
            line: self,
        }
    }

    /// Counts a release of the seat and wakes the waiting reads.
    fn released(&self) {
        self.line().releases += 1;
        self.moved.notify_all();
    }
}

/// A read's place in the line. Dropping it passes the turn on: the read
/// took the seat, was cancelled, or ran out of its bound.
struct Place<'a> {
    line: &'a SeatLine,
    place: u64,
}

impl Place<'_> {
    /// Sleeps up to `slice` unless the line has moved since `seen`, and
    /// answers what the place sees now.
    fn wait(&self, seen: Look, slice: Duration) -> Look {
        let line = self.line.line();
        if line.look(self.place) != seen {
            return line.look(self.place);
        }
        let (line, _) = self
            .line
            .moved
            .wait_timeout(line, slice)
            .unwrap_or_else(PoisonError::into_inner);
        line.look(self.place)
    }
}

impl Drop for Place<'_> {
    fn drop(&mut self) {
        self.line.line().pass(self.place);
        self.line.moved.notify_all();
    }
}

/// The seat, taken through the line. Letting it go counts a release and
/// wakes the waiting reads, after the seat's mutex is unlocked.
struct SeatGuard<'a> {
    seat: Option<MutexGuard<'a, ReadSeat>>,
    line: &'a SeatLine,
}

impl std::ops::Deref for SeatGuard<'_> {
    type Target = ReadSeat;

    fn deref(&self) -> &ReadSeat {
        self.seat
            .as_ref()
            .expect("the seat is held until the guard drops")
    }
}

impl std::ops::DerefMut for SeatGuard<'_> {
    fn deref_mut(&mut self) -> &mut ReadSeat {
        self.seat
            .as_mut()
            .expect("the seat is held until the guard drops")
    }
}

impl Drop for SeatGuard<'_> {
    fn drop(&mut self) {
        drop(self.seat.take());
        self.line.released();
    }
}

/// What a read on the seat came to.
enum SeatOutcome<T> {
    /// The read's own answer: the rows, or an error that is the read's
    /// (a cancellation, a refused argument, a write sent to the read
    /// connection).
    Answered(Result<T, VaultError>),
    /// The read runs again on the session's connection.
    Fallback(Fallback),
}

/// The SQLite failure a read returned, when it returned one as such (the
/// design §3: the classifier sees only the errors a read returns as SQLite
/// errors; a read that maps one to an answer of its own keeps it). Under
/// rusqlite's `bundled` feature a prepare error with an offset arrives as
/// `SqlInputError` and passes through as the read's own answer; the
/// statements of the reads on the seat (Quick Open's rank, the tree's and
/// the tag tree's pages, and since CB-45d the four search statements and
/// the filter's one) are fixed or assembled from fixed fragments with
/// their values bound, so they meet none.
fn sqlite_failure(error: &VaultError) -> Option<&rusqlite::ffi::Error> {
    match error {
        VaultError::Db(db::DbError::Sqlite(rusqlite::Error::SqliteFailure(failure, _))) => {
            Some(failure)
        }
        _ => None,
    }
}

fn is_busy(failure: &rusqlite::ffi::Error) -> bool {
    matches!(
        failure.code,
        rusqlite::ErrorCode::DatabaseBusy | rusqlite::ErrorCode::DatabaseLocked
    )
}

/// Whether the connection is outside any transaction with no statement
/// stepping: what a read must leave behind (the design §4's first rule).
pub(super) fn idle(conn: &Connection) -> bool {
    if !conn.is_autocommit() {
        return false;
    }
    // SAFETY: the connection's own handle; `sqlite3_next_stmt` and
    // `sqlite3_stmt_busy` walk its prepared statements without changing
    // them, and the borrow of `conn` keeps the handle alive.
    unsafe {
        let db = conn.handle();
        let mut statement = rusqlite::ffi::sqlite3_next_stmt(db, std::ptr::null_mut());
        while !statement.is_null() {
            if rusqlite::ffi::sqlite3_stmt_busy(statement) != 0 {
                return false;
            }
            statement = rusqlite::ffi::sqlite3_next_stmt(db, statement);
        }
    }
    true
}

/// Ends the read transaction a panic left open (the spec's red team, m2):
/// armed after `BEGIN`, disarmed by the explicit end.
struct EndOnUnwind<'a>(Option<&'a Connection>);

impl Drop for EndOnUnwind<'_> {
    fn drop(&mut self) {
        if let Some(conn) = self.0.take()
            && !conn.is_autocommit()
        {
            let _ = conn.execute_batch("ROLLBACK");
        }
    }
}

/// What one read transaction on the read connection came to.
struct ReadTransaction<T> {
    /// The read's answer, or the error that stopped it from beginning.
    answer: Result<T, VaultError>,
    /// Whether `BEGIN` itself failed.
    begun: bool,
    /// The error ending the transaction gave, if any.
    end_error: Option<rusqlite::Error>,
}

/// One read transaction (the design §4 step 4). The progress handler is
/// registered for the read and cleared before the end, and the statement
/// that ends the transaction is never taken from the statement cache
/// (`execute_batch`), so a cancelled token cannot interrupt the end and
/// leave the snapshot open.
fn read_transaction<T>(
    conn: &Connection,
    cancel: &CancelToken,
    read: &impl Fn(&Connection) -> Result<T, VaultError>,
) -> ReadTransaction<T> {
    if let Err(error) = begin(conn) {
        return ReadTransaction {
            answer: Err(error.into()),
            begun: false,
            end_error: None,
        };
    }
    let mut unwind = EndOnUnwind(Some(conn));
    let answer = directory_page::with_sqlite_cancellation(conn, cancel, || {
        #[cfg(test)]
        if let Some(error) = read_seat_test_hook::fire(read_seat_test_hook::Point::Read) {
            return Err(error.into());
        }
        read(conn)
    });
    let end_error = end(conn).err();
    unwind.0 = None;
    ReadTransaction {
        answer,
        begun: true,
        end_error,
    }
}

fn begin(conn: &Connection) -> rusqlite::Result<()> {
    conn.execute_batch("BEGIN")
}

fn end(conn: &Connection) -> rusqlite::Result<()> {
    #[cfg(test)]
    if let Some(error) = read_seat_test_hook::fire(read_seat_test_hook::Point::End) {
        // The seam stands in for an end that failed: the transaction is
        // left as it is.
        return Err(error);
    }
    conn.execute_batch("COMMIT")
}

impl VaultSession {
    /// Plan 47 CB-45b (#1718; CB-45's design §4): runs `read` in one read
    /// transaction on the session's read connection, opened on first use;
    /// or on the session's connection when there is none, the seat is not
    /// free within 250 ms, or SQLite refuses the read in a way the session's
    /// connection can answer (§3). `read` may run twice, once on each. It
    /// registers no progress handler of its own: this function registers
    /// one on whichever connection runs it. Its waits for the seat and for
    /// the session's connection end within one slice of `cancel`; the first
    /// open of the read connection, which runs under the seat, does not
    /// watch `cancel`, so a read cancelled during that open answers when the
    /// open ends (CB-45's design accepts it; the held-open fact).
    pub(super) fn read_indexed<T>(
        &self,
        cancel: &CancelToken,
        read: impl Fn(&Connection) -> Result<T, VaultError>,
    ) -> Result<T, VaultError> {
        self.read_indexed_from(cancel, None, |conn, _| read(conn))
    }

    /// Plan 47 CB-45c (#1718): [`Self::read_indexed`], telling `read` which
    /// connection, and which open of the read connection, runs it. With
    /// `pinned`, a page's continuation runs only on the source that issued
    /// it (Call J (b)):
    /// - one the session's connection issued runs there, without the seat;
    /// - one the read connection issued waits for the seat under `cancel`,
    ///   with no bound, so contention between reads never refuses it. It is
    ///   refused with its refusal, before anything is read, when another
    ///   open of the read connection holds the seat, and when the read falls
    ///   back, before the session's connection is waited for.
    pub(super) fn read_indexed_from<T>(
        &self,
        cancel: &CancelToken,
        pinned: Pinned,
        read: impl Fn(&Connection, ReadSource) -> Result<T, VaultError>,
    ) -> Result<T, VaultError> {
        cancel.check()?;
        let bound = match pinned {
            Some((ReadSource::Main, _)) => {
                return self.read_on_main(cancel, &read, Fallback::IssuedByMain);
            }
            Some((ReadSource::Reader { .. }, _)) => None,
            None => Some(seat_wait_bound()),
        };
        let fallback = match self.take_read_seat(cancel, bound)? {
            Some(mut seat) => match self.read_on_seat(&mut seat, cancel, pinned, &read) {
                SeatOutcome::Answered(answer) => return answer,
                // The seat is released here, before the wait for the
                // session's connection: the two are never held together.
                SeatOutcome::Fallback(fallback) => fallback,
            },
            None => Fallback::SeatBusy,
        };
        if let Some((ReadSource::Reader { .. }, refusal)) = pinned {
            return Err(refusal());
        }
        self.read_on_main(cancel, &read, fallback)
    }

    /// The seat, within `bound` when there is one (the design §4 step 2):
    /// cancellable, and a seat poisoned by a panic inside a read is
    /// recovered, its connection retired, and its poison cleared, so one
    /// panic does not send every later read through the recovery (the
    /// spec's red team, m3). The read waits in the seat's line (#2186):
    /// it tries the seat only when it has the turn, and its place, dropped
    /// on every way out, passes the turn on.
    fn take_read_seat(
        &self,
        cancel: &CancelToken,
        bound: Option<Duration>,
    ) -> Result<Option<SeatGuard<'_>>, VaultError> {
        let started = Instant::now();
        let (place, mut look) = self.read_line.join();
        #[cfg(test)]
        let mut logged_wait = false;
        loop {
            cancel.check()?;
            if look.turn {
                match self.read_seat.try_lock() {
                    Ok(seat) => {
                        let seat = self.read_line.holding(seat);
                        cancel.check()?;
                        return Ok(Some(seat));
                    }
                    Err(TryLockError::Poisoned(poisoned)) => {
                        let mut seat = self.read_line.holding(poisoned.into_inner());
                        let retired = seat.retire(self.read_now());
                        self.read_seat.clear_poison();
                        log::warn!(
                            "a read on the session's read connection panicked; it was closed"
                        );
                        #[cfg(test)]
                        if let Some(generation) = retired {
                            self.log_read(ReadEvent::Retired { generation });
                        }
                        #[cfg(not(test))]
                        let _ = retired;
                        cancel.check()?;
                        return Ok(Some(seat));
                    }
                    Err(TryLockError::WouldBlock) => {}
                }
            }
            #[cfg(test)]
            if !logged_wait {
                logged_wait = true;
                self.log_read(ReadEvent::WaitingForSeat);
            }
            let slice = match bound {
                Some(bound) => {
                    let waited = started.elapsed();
                    if waited >= bound {
                        return Ok(None);
                    }
                    WAIT_SLICE.min(bound - waited)
                }
                None => WAIT_SLICE,
            };
            look = place.wait(look, slice);
        }
    }

    fn read_on_seat<T>(
        &self,
        seat: &mut ReadSeat,
        cancel: &CancelToken,
        pinned: Pinned,
        read: &impl Fn(&Connection, ReadSource) -> Result<T, VaultError>,
    ) -> SeatOutcome<T> {
        if let Err(fallback) = self.ensure_read_connection(seat) {
            return SeatOutcome::Fallback(fallback);
        }
        let SeatState::Open { conn, generation } = &seat.state else {
            unreachable!("ensure_read_connection leaves the seat open");
        };
        let generation = *generation;
        let source = ReadSource::Reader { generation };
        if let Some((issued_by, refusal)) = pinned
            && issued_by != source
        {
            // The read's own answer: it keeps the read connection.
            #[cfg(test)]
            self.log_read(ReadEvent::ServedByReader { generation });
            return SeatOutcome::Answered(Err(refusal()));
        }
        let ran = read_transaction(conn, cancel, &|conn: &Connection| read(conn, source));
        let mut retire = false;
        if let Some(error) = &ran.end_error {
            // An end that failed keeps the connection only when it is
            // confirmed outside its transaction with nothing stepping; a
            // connection still inside its transaction would pin the log.
            // The read's answer was already read, so nothing runs again.
            retire = !idle(conn);
            log::debug!("ending a read on the read connection failed: {error}");
        }
        let outcome = match ran.answer {
            Ok(rows) => SeatOutcome::Answered(Ok(rows)),
            Err(error) => match sqlite_failure(&error) {
                // The read's own answer: a cancellation, a refused argument.
                None => SeatOutcome::Answered(Err(error)),
                Some(failure) if is_busy(failure) => SeatOutcome::Fallback(Fallback::Busy),
                // The primary code alone: the read sent a write to the read
                // connection. A defect in the read, not the connection; on
                // the session's connection the write would succeed.
                Some(failure)
                    if ran.begun && failure.extended_code == rusqlite::ffi::SQLITE_READONLY =>
                {
                    SeatOutcome::Answered(Err(error))
                }
                Some(failure) => {
                    log::debug!("a read on the read connection failed: {failure}");
                    retire = true;
                    SeatOutcome::Fallback(Fallback::ConnectionFailed)
                }
            },
        };
        if matches!(outcome, SeatOutcome::Answered(Ok(_))) {
            seat.warned_retirement = false;
        }
        if retire {
            seat.retire(self.read_now());
            seat.log_retirement(generation);
            #[cfg(test)]
            self.log_read(ReadEvent::Retired { generation });
        }
        #[cfg(test)]
        if let SeatOutcome::Answered(_) = &outcome {
            self.log_read(ReadEvent::ServedByReader { generation });
        }
        outcome
    }

    /// Opens the read connection when there is none and the rules allow an
    /// attempt (the design §3).
    fn ensure_read_connection(&self, seat: &mut ReadSeat) -> Result<(), Fallback> {
        match &seat.state {
            SeatState::Open { .. } => return Ok(()),
            SeatState::Never => return Err(Fallback::NoReadConnection),
            SeatState::Retired { at } if self.read_now().duration_since(*at) < REOPEN_SPACING => {
                return Err(Fallback::OpenSpacing);
            }
            SeatState::Retired { .. } | SeatState::Unopened => {}
        }
        #[cfg(test)]
        let opening = Instant::now();
        let opened = self.open_read_connection();
        #[cfg(test)]
        read_seat_timing_test_hook::record_open(opening.elapsed());
        match opened {
            Ok(db::ReaderOpen::Opened(conn)) => {
                seat.generation += 1;
                seat.state = SeatState::Open {
                    conn,
                    generation: seat.generation,
                };
                seat.log_working(true);
                #[cfg(test)]
                self.log_read(ReadEvent::Opened {
                    generation: seat.generation,
                });
                Ok(())
            }
            // Each answer named, so an answer added later is placed by hand
            // (the diff red team's F8).
            Ok(db::ReaderOpen::NotWal | db::ReaderOpen::NotReadOnly) => {
                Err(self.no_read_connection(seat))
            }
            // CB-45c, Call F (a): on macOS and Linux, the file at the cache's
            // name is not the file the session's connection opened, or that
            // file's identity could not be read.
            #[cfg(all(
                any(target_os = "macos", target_os = "linux"),
                target_pointer_width = "64"
            ))]
            Ok(db::ReaderOpen::NotSameFile) => Err(self.no_read_connection(seat)),
            Err(error) => {
                seat.state = SeatState::Retired {
                    at: self.read_now(),
                };
                seat.log_working(false);
                log::debug!("the read connection did not open: {error}");
                #[cfg(test)]
                self.log_read(ReadEvent::OpenFailed);
                Err(Fallback::OpenFailed)
            }
        }
    }

    /// The session has no read connection for its life (the design §3): its
    /// reads are served by its own connection from then on.
    fn no_read_connection(&self, seat: &mut ReadSeat) -> Fallback {
        seat.state = SeatState::Never;
        seat.log_working(false);
        #[cfg(test)]
        self.log_read(ReadEvent::NoReadConnection);
        Fallback::NoReadConnection
    }

    /// Opens the read connection. A failure is described by SQLite's code
    /// alone: rusqlite's `CannotOpen` message ends with the anchored path
    /// SQLite was given, and the debug log carries no path (the #507 rule;
    /// the diff red team's n4).
    fn open_read_connection(&self) -> Result<db::ReaderOpen, String> {
        #[cfg(test)]
        if let Some(error) = read_seat_test_hook::fire(read_seat_test_hook::Point::Open) {
            return Err(open_failure(&error));
        }
        let path = self
            .interior
            .sqlite_path("cache.sqlite")
            .map_err(|_| "the cache path did not resolve".to_owned())?;
        let pages = self.config.max_db_cache_pages;
        #[cfg(all(
            any(target_os = "macos", target_os = "linux"),
            target_pointer_width = "64"
        ))]
        let opened = match self.cache_identity {
            Some(expected) => db::open_reader_of(&path, pages, expected),
            // The diff red team's F5: SQLite reported no identity for the
            // file the session's connection opened, so no open can show that
            // it reaches that file. The session has no read connection; it
            // opened, and its own connection serves its reads (fail closed).
            None => Ok(db::ReaderOpen::NotSameFile),
        };
        #[cfg(not(all(
            any(target_os = "macos", target_os = "linux"),
            target_pointer_width = "64"
        )))]
        let opened = db::open_reader(&path, pages);
        opened.map_err(|error| open_failure(&error))
    }

    /// The read on the session's connection (the design §4 step 5): the
    /// wait for it is cancellable, a poisoned mutex is met as the session's
    /// other reads meet it, and the read runs in autocommit, as it always
    /// has, under the progress handler registered on that connection (the
    /// spec's red team, m5).
    fn read_on_main<T>(
        &self,
        cancel: &CancelToken,
        read: &impl Fn(&Connection, ReadSource) -> Result<T, VaultError>,
        fallback: Fallback,
    ) -> Result<T, VaultError> {
        log::debug!("a read runs on the session's connection: {fallback:?}");
        #[cfg(test)]
        self.log_read(ReadEvent::ServedByMain(fallback));
        let conn = lock_main_cancellable(&self.conn, cancel)?;
        directory_page::with_sqlite_cancellation(&conn, cancel, || read(&conn, ReadSource::Main))
    }

    /// The read seat's clock: the time, plus a fact's step in tests.
    fn read_now(&self) -> Instant {
        let now = Instant::now();
        #[cfg(test)]
        let now = now
            + Duration::from_millis(
                self.read_clock_offset_ms
                    .load(std::sync::atomic::Ordering::SeqCst),
            );
        now
    }

    #[cfg(test)]
    fn log_read(&self, event: ReadEvent) {
        self.read_log
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .push(event);
    }

    /// Test seam (CB-45b): what each read on the seat did since the last
    /// call, in order.
    #[cfg(test)]
    pub(super) fn take_read_log_for_tests(&self) -> Vec<ReadEvent> {
        std::mem::take(
            &mut *self
                .read_log
                .lock()
                .unwrap_or_else(std::sync::PoisonError::into_inner),
        )
    }

    /// Test seam (CB-45c, Codex round 1): whether a read has logged `event`
    /// since the last take, without taking the log.
    #[cfg(test)]
    pub(super) fn read_log_has_for_tests(&self, event: ReadEvent) -> bool {
        self.read_log
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .contains(&event)
    }

    /// Test seam (CB-45b): moves the read seat's clock on.
    #[cfg(test)]
    pub(super) fn step_read_clock_for_tests(&self, by: Duration) {
        self.read_clock_offset_ms.fetch_add(
            u64::try_from(by.as_millis()).unwrap(),
            std::sync::atomic::Ordering::SeqCst,
        );
    }

    /// Test seam (CB-45b): runs `inspect` on the read connection, opening it
    /// first if the rules allow; `None` when there is none.
    #[cfg(test)]
    pub(super) fn with_read_connection_for_tests<R>(
        &self,
        inspect: impl FnOnce(&Connection) -> R,
    ) -> Option<R> {
        let mut seat = self
            .read_seat
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        self.ensure_read_connection(&mut seat).ok()?;
        seat.connection().map(inspect)
    }

    /// Test seam (CB-45b): this session has no read connection from now on,
    /// so every read runs on the session's connection.
    #[cfg(test)]
    pub(super) fn disable_read_connection_for_tests(&self) {
        self.read_seat
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .state = SeatState::Never;
    }

    /// Test seam (CB-45b): holds the read seat, as a read in flight does.
    #[cfg(test)]
    pub(super) fn hold_read_seat_for_tests(&self) -> MutexGuard<'_, ReadSeat> {
        self.read_seat
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
    }
}

/// The session's connection for a read that fell back: cancellable, slice
/// by slice, and a poisoned mutex met as the session's `.expect` meets it.
/// Not `lock_cancellable`, whose answer to a poisoned mutex speaks of an
/// interrupted structural operation.
fn lock_main_cancellable<'a>(
    mutex: &'a Mutex<Connection>,
    cancel: &CancelToken,
) -> Result<MutexGuard<'a, Connection>, VaultError> {
    loop {
        cancel.check()?;
        match mutex.try_lock() {
            Ok(conn) => {
                cancel.check()?;
                return Ok(conn);
            }
            Err(TryLockError::WouldBlock) => std::thread::sleep(WAIT_SLICE),
            Err(TryLockError::Poisoned(poisoned)) => {
                panic!("session connection mutex: {poisoned}")
            }
        }
    }
}

/// Test seam (CB-45b): named points of a read on the seat, on the calling
/// thread. A hook answers an error to stand in for SQLite's there (the
/// open, the read inside its transaction, the end); it may also block, to
/// hold the seat.
#[cfg(test)]
pub(super) mod read_seat_test_hook {
    use std::cell::RefCell;

    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    pub(crate) enum Point {
        Open,
        Read,
        End,
        /// Just after the session's connection opened the cache, where the
        /// session takes the identity SQLite reported (CB-45c, Call F (a)).
        /// A hook's error stands in for an open that reported none.
        #[cfg(all(
            any(target_os = "macos", target_os = "linux"),
            target_pointer_width = "64"
        ))]
        Identity,
    }

    type PointHook = Box<dyn Fn(Point) -> Option<rusqlite::Error>>;

    thread_local! {
        static HOOK: RefCell<Option<PointHook>> = const { RefCell::new(None) };
    }

    pub(crate) fn install(hook: PointHook) {
        HOOK.with(|slot| *slot.borrow_mut() = Some(hook));
    }

    pub(crate) fn clear() {
        HOOK.with(|slot| *slot.borrow_mut() = None);
    }

    pub(super) fn fire(point: Point) -> Option<rusqlite::Error> {
        HOOK.with(|slot| slot.borrow().as_ref().and_then(|hook| hook(point)))
    }

    /// A SQLite error with `code` as its extended code.
    pub(crate) fn sqlite_error(code: std::os::raw::c_int) -> rusqlite::Error {
        rusqlite::Error::SqliteFailure(rusqlite::ffi::Error::new(code), None)
    }
}

/// Test seam (plan 47 CB-46, 1955/7273898338.3): the read seat's timings on
/// the calling thread. A fact may lengthen the seat's wait bound, so that
/// only a missing cancellation sends a rank waiting for the seat to the
/// session's connection, not a test thread descheduled past 250 ms. It may
/// read how long the thread's last open of the read connection took,
/// measured on the thread that opened it, so a descheduled test thread
/// cannot stretch it.
#[cfg(test)]
pub(super) mod read_seat_timing_test_hook {
    use std::cell::Cell;
    use std::time::Duration;

    thread_local! {
        static WAIT_BOUND: Cell<Option<Duration>> = const { Cell::new(None) };
        static LAST_OPEN: Cell<Option<Duration>> = const { Cell::new(None) };
    }

    pub(crate) fn set_seat_wait_bound(bound: Option<Duration>) {
        WAIT_BOUND.with(|slot| slot.set(bound));
    }

    pub(super) fn seat_wait_bound() -> Option<Duration> {
        WAIT_BOUND.with(Cell::get)
    }

    pub(super) fn record_open(took: Duration) {
        LAST_OPEN.with(|slot| slot.set(Some(took)));
    }

    pub(crate) fn take_last_open() -> Option<Duration> {
        LAST_OPEN.with(Cell::take)
    }
}
