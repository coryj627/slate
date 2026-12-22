// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Plan 44 WB-31 (#1484): two sessions in one process. The counter seams
//! that tell one session's page cache from the process's, and the guards
//! that the sessions keep their caches apart.
//!
//! libsqlite3-sys 0.38 built SQLite with `SQLITE_ENABLE_MEMORY_MANAGEMENT`,
//! under which every connection in the process drew pages from one pool:
//! WB-31's bench proved the older session's cache emptied while a newer one
//! scanned (1.51x on a 10k-note rescan). libsqlite3-sys 0.39 (#1911) builds
//! without it. A fact that reads an exact cache or process value runs its
//! body alone in a child process ([`run_alone`]), so no other test's
//! connection moves it, under either build.

use super::common::make_vault;
use super::*;

fn scanned_vault(notes: usize) -> (tempfile::TempDir, VaultSession) {
    let (tmp, session) = make_vault(|provider| {
        for index in 0..notes {
            provider
                .write_file(
                    &format!("note{index}.md"),
                    format!(
                        "# Note {index}\n\nBody of note {index} with #tag{}.\n",
                        index % 7
                    )
                    .as_bytes(),
                )
                .unwrap();
        }
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    (tmp, session)
}

#[test]
fn db_cache_status_reads_this_connections_counters() {
    let (_tmp, session) = scanned_vault(50);
    let after_scan = session.db_cache_status();
    assert!(after_scan.main.used > 0, "{after_scan:?}");
    assert!(after_scan.main.miss > 0, "{after_scan:?}");
    assert_eq!(
        after_scan.worker, None,
        "the compactor's connection is not open yet"
    );

    let count = || -> i64 {
        let conn = session.conn.lock().unwrap();
        conn.query_row("SELECT count(*) FROM files", [], |row| row.get(0))
            .unwrap()
    };
    count();
    let before = session.db_cache_status().main;
    count();
    let after = session.db_cache_status().main;
    assert!(
        after.hit > before.hit,
        "a repeated query hit no cached page: {before:?} -> {after:?}"
    );

    session.open_worker_connection_for_tests();
    let with_worker = session.db_cache_status();
    let worker = with_worker
        .worker
        .expect("the compactor's connection is open");
    assert!(worker.used >= 0, "{with_worker:?}");
}

/// The process reading is the process's: run alone, so nothing else moves it.
#[test]
fn process_cache_status_reads_the_process_counters() {
    run_alone("session::tests::two_sessions::process_cache_status_child");
}

/// Fills an in-memory temp table of at least 8 MiB on one connection while
/// the other is untouched. `temp_store` is MEMORY, so those pages stay in the
/// connection's cache, and no LRU evicts them.
fn pad(session: &VaultSession) {
    let conn = session.conn.lock().unwrap();
    conn.execute_batch(
        "CREATE TEMP TABLE wb31_pad(x BLOB);
         WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 1024)
         INSERT INTO wb31_pad SELECT zeroblob(8192) FROM n;",
    )
    .unwrap();
}

#[test]
fn process_cache_status_child() {
    if !is_alone_child("session::tests::two_sessions::process_cache_status_child") {
        return;
    }
    const EIGHT_MIB: i64 = 8 * 1024 * 1024;
    let (_a_tmp, a) = scanned_vault(50);
    let (_b_tmp, b) = scanned_vault(50);

    let a0 = a.db_cache_status().main;
    let b0 = b.db_cache_status().main;
    let p0 = db::process_cache_status();
    pad(&b);
    let a1 = a.db_cache_status().main;
    let b1 = b.db_cache_status().main;
    let p1 = db::process_cache_status();
    let b_growth = b1.used - b0.used;
    assert_eq!(a1.used, a0.used, "A's reading moved while only B allocated");
    assert!(b_growth >= EIGHT_MIB, "B grew {b_growth} bytes");
    assert!(
        p1.memory_used - p0.memory_used >= b_growth / 2,
        "the process memory moved {} for B's {b_growth}",
        p1.memory_used - p0.memory_used
    );
    assert!(
        p1.pagecache_overflow - p0.pagecache_overflow >= b_growth / 2,
        "the page-cache overflow moved {} for B's {b_growth}",
        p1.pagecache_overflow - p0.pagecache_overflow
    );

    pad(&a);
    let a2 = a.db_cache_status().main;
    let b2 = b.db_cache_status().main;
    let p2 = db::process_cache_status();
    let a_growth = a2.used - a1.used;
    assert_eq!(b2.used, b1.used, "B's reading moved while only A allocated");
    assert!(a_growth >= EIGHT_MIB, "A grew {a_growth} bytes");
    assert!(
        p2.memory_used - p1.memory_used >= a_growth / 2,
        "the process memory moved {} for A's {a_growth}",
        p2.memory_used - p1.memory_used
    );
    assert!(
        p2.pagecache_overflow - p1.pagecache_overflow >= a_growth / 2,
        "the page-cache overflow moved {} for A's {a_growth}",
        p2.pagecache_overflow - p1.pagecache_overflow
    );
}

/// A vault of `notes` notes with a `cache_pages` page cache, scanned. A
/// small cache that one session's working set fills is where a shared pool
/// shows: 2,500 of these notes in 256 pages, as the bench's 10k notes fill
/// 4,096.
fn vault_with_cache(notes: usize, cache_pages: u32) -> (tempfile::TempDir, VaultSession) {
    let tmp = tempfile::tempdir().unwrap();
    let root = tmp.path().to_path_buf();
    let writer = FsVaultProvider::new(root.clone());
    for index in 0..notes {
        writer
            .write_file(
                &format!("note{index}.md"),
                format!(
                    "# Note {index}\n\nBody of note {index} with #tag{}.\n",
                    index % 7
                )
                .as_bytes(),
            )
            .unwrap();
    }
    let mut config = SessionConfig::new(root.join(".slate"));
    config.max_db_cache_pages = cache_pages;
    let session = VaultSession::open(Arc::new(FsVaultProvider::new(root)), config).unwrap();
    session.scan_initial(&CancelToken::new()).unwrap();
    (tmp, session)
}

/// #1484's mechanism, held shut: a newer session's scan leaves the older
/// session's cache exactly where it was. Under libsqlite3-sys 0.38's shared
/// pool B's scan evicted A's pages; a build that brings that pool back fails
/// here. Run alone, where no other test's connection is open.
#[test]
fn a_newer_sessions_scan_leaves_the_older_sessions_cache() {
    run_alone(
        "session::tests::two_sessions::a_newer_sessions_scan_leaves_the_older_sessions_cache_child",
    );
}

#[test]
fn a_newer_sessions_scan_leaves_the_older_sessions_cache_child() {
    if !is_alone_child(
        "session::tests::two_sessions::a_newer_sessions_scan_leaves_the_older_sessions_cache_child",
    ) {
        return;
    }
    let (_a_tmp, a) = vault_with_cache(2_500, 256);
    let before = a.db_cache_status().main;
    assert!(before.used > 0, "{before:?}");

    let (_b_tmp, _b) = vault_with_cache(2_500, 256);

    let after = a.db_cache_status().main;
    assert_eq!(
        after.used, before.used,
        "a newer session's scan evicted the older session's pages: the page pool is shared again"
    );
}

/// The timing half: the older session's no-change rescan with a newer one
/// open stays within [`LIMIT`] of its rescan alone, and its cache holds
/// between rescans. Runs only alone (`--release`, by name): every bulk run
/// skips `perf_guard_`.
///
/// How a reading is judged is pinned on synthetic samples by the facts
/// below it:
/// - A **median**, so most rescans slowed fails.
/// - "Alone" is read before B opens and again after B closes, so a runner
///   slowing steadily through the reading is not read as B's cost.
/// - A reading over the limit is taken once more from fresh sessions, and
///   the guard fails only when both are over.
///
/// #1923: the median of six, with "alone" read only before B, once read
/// 1.25 on a 46 ms rescan under libsqlite3-sys 0.39, with no shared pool.
/// The measurements are in BENCHMARKS.md.
#[test]
fn perf_guard_two_sessions_do_not_evict_each_others_cache() {
    if let Err(why) = within_limit_on_a_fresh_reading(two_sessions_reading) {
        panic!("{why}");
    }
}

/// The most A's median rescan with B open may take, against its median
/// alone.
const LIMIT: f64 = 1.25;

/// Rescans per phase of [`two_sessions_reading`].
const RESCANS: usize = 12;

/// One reading of [`perf_guard_two_sessions_do_not_evict_each_others_cache`],
/// from fresh sessions.
struct TwoSessionsReading {
    /// A's rescans before B opened, then after B closed.
    alone: Vec<f64>,
    /// A's rescans with B open.
    with_b: Vec<f64>,
    used_before: i64,
    used_after: i64,
}

impl TwoSessionsReading {
    fn ratio(&self) -> f64 {
        median(&self.with_b) / median(&self.alone)
    }

    /// A's cache held between its rescans with B open.
    fn cache_held(&self) -> Result<(), String> {
        if self.used_after * 10 >= self.used_before * 9 {
            Ok(())
        } else {
            Err(format!(
                "A's cache fell between its rescans: {} -> {}",
                self.used_before, self.used_after
            ))
        }
    }

    fn describe(&self) -> String {
        format!(
            "{:.2}x (median {:.4}s with B, {:.4}s alone)",
            self.ratio(),
            median(&self.with_b),
            median(&self.alone)
        )
    }
}

fn median(samples: &[f64]) -> f64 {
    let mut sorted = samples.to_vec();
    sorted.sort_by(f64::total_cmp);
    let middle = sorted.len() / 2;
    if sorted.len().is_multiple_of(2) {
        (sorted[middle - 1] + sorted[middle]) / 2.0
    } else {
        sorted[middle]
    }
}

/// Takes a reading. A reading whose cache fell fails at once. One over
/// [`LIMIT`] is taken again, and the guard fails only when both are over.
fn within_limit_on_a_fresh_reading(
    mut take: impl FnMut() -> TwoSessionsReading,
) -> Result<TwoSessionsReading, String> {
    let first = take();
    first.cache_held()?;
    if first.ratio() <= LIMIT {
        return Ok(first);
    }
    let second = take();
    second.cache_held()?;
    if second.ratio() <= LIMIT {
        return Ok(second);
    }
    Err(format!(
        "A rescanned slower with B open in two readings from fresh sessions: {}, then {}",
        first.describe(),
        second.describe()
    ))
}

fn two_sessions_reading() -> TwoSessionsReading {
    const NOTES: usize = 2_500;
    const PAGES: u32 = 256;
    let rescans = |session: &VaultSession| -> Vec<f64> {
        (0..RESCANS)
            .map(|_| {
                let started = std::time::Instant::now();
                session
                    .rescan_with_progress(&CancelToken::new(), None)
                    .unwrap();
                started.elapsed().as_secs_f64()
            })
            .collect()
    };
    let (_a_tmp, a) = vault_with_cache(NOTES, PAGES);
    let mut alone = rescans(&a);

    let (_b_tmp, b) = vault_with_cache(NOTES, PAGES);
    let used_before = a.db_cache_status().main.used;
    let with_b = rescans(&a);
    let used_after = a.db_cache_status().main.used;
    drop(b);

    alone.extend(rescans(&a));
    TwoSessionsReading {
        alone,
        with_b,
        used_before,
        used_after,
    }
}

/// A reading of `alone` and `with_b` rescan times, in milliseconds.
fn synthetic(alone: &[f64], with_b: &[f64]) -> TwoSessionsReading {
    TwoSessionsReading {
        alone: alone.iter().map(|ms| ms / 1000.0).collect(),
        with_b: with_b.iter().map(|ms| ms / 1000.0).collect(),
        used_before: 0,
        used_after: 0,
    }
}

/// #1923 (Codex): a slowdown of most rescans fails, not only of every one.
#[test]
fn the_two_sessions_ratio_fails_when_most_rescans_slow_down() {
    let alone = [46.0; 24];
    let every = [69.0; 12];
    let mut most = [69.0; 12];
    most[..5].fill(46.0);
    let mut one = [46.0; 12];
    one[0] = 69.0;
    assert!(synthetic(&alone, &every).ratio() > LIMIT);
    assert!(synthetic(&alone, &most).ratio() > LIMIT);
    assert!(synthetic(&alone, &one).ratio() <= LIMIT);
}

/// A runner slowing steadily through a reading is not read as B's cost:
/// "alone" brackets the rescans with B open.
#[test]
fn the_two_sessions_ratio_reads_alone_on_both_sides_of_b() {
    let before = [46.0; 12];
    let with_b = [53.0; 12];
    let after = [60.0; 12];
    let alone: Vec<f64> = before.iter().chain(&after).copied().collect();
    let reading = synthetic(&alone, &with_b);
    assert!(
        (reading.ratio() - 1.0).abs() < 0.01,
        "{}",
        reading.describe()
    );
    assert!(synthetic(&before, &with_b).ratio() > 1.1);
}

/// One reading over the limit is taken again from fresh sessions; the guard
/// fails only when both are over, and takes no second reading after a pass.
#[test]
fn a_two_sessions_reading_over_the_limit_fails_only_when_a_fresh_one_agrees() {
    let over = || synthetic(&[46.0; 24], &[69.0; 12]);
    let under = || synthetic(&[46.0; 24], &[46.0; 12]);

    let mut taken = 0;
    assert!(
        within_limit_on_a_fresh_reading(|| {
            taken += 1;
            under()
        })
        .is_ok()
    );
    assert_eq!(taken, 1);

    let mut taken = 0;
    let passed = within_limit_on_a_fresh_reading(|| {
        taken += 1;
        if taken == 1 { over() } else { under() }
    });
    assert!(passed.is_ok());
    assert_eq!(taken, 2);

    let mut taken = 0;
    let failed = within_limit_on_a_fresh_reading(|| {
        taken += 1;
        over()
    });
    assert_eq!(taken, 2);
    let why = failed.err().expect("two readings over the limit fail");
    assert!(why.contains("1.50x"), "{why}");
}

/// Codex round 2: a reading in which A's cache fell fails at once, whatever
/// its timing. The retry is for scheduler noise, and eviction is not noise.
#[test]
fn a_two_sessions_reading_whose_cache_fell_fails_without_a_second_reading() {
    let evicted = |with_b: &[f64]| TwoSessionsReading {
        used_before: 100,
        used_after: 80,
        ..synthetic(&[46.0; 24], with_b)
    };
    for with_b in [[69.0; 12], [46.0; 12]] {
        let mut taken = 0;
        let judged = within_limit_on_a_fresh_reading(|| {
            taken += 1;
            if taken == 1 {
                evicted(&with_b)
            } else {
                synthetic(&[46.0; 24], &[46.0; 12])
            }
        });
        assert_eq!(taken, 1, "a second reading was taken after the cache fell");
        let why = judged.err().expect("a reading whose cache fell fails");
        assert!(why.contains("100 -> 80"), "{why}");
    }
}
// --- #1917: every connection core opens is configured -------------------

/// How many of forty statements offered to `conn`'s statement cache it
/// keeps. rusqlite has no getter for the capacity.
fn statement_cache_keeps(conn: &Connection) -> usize {
    conn.flush_prepared_statement_cache();
    for statement in 0..40 {
        drop(
            conn.prepare_cached(&format!(
                "SELECT {statement} /* statement cache capacity */"
            ))
            .unwrap(),
        );
    }
    let kept = super::common::cached_statements(conn)
        .iter()
        .filter(|statement| statement.sql.contains("statement cache capacity"))
        .count();
    conn.flush_prepared_statement_cache();
    kept
}

/// What #1917 asks of a connection, as the connection itself reports it.
#[derive(Debug, PartialEq, Eq)]
struct Configured {
    /// The query planner stability guarantee: the planner looks at no bound
    /// value, so no statement is compiled again when its bindings change.
    one_plan_per_statement: bool,
    statement_cache_keeps: usize,
    /// `LIKE` ignores ASCII case, so it can use an index only where the
    /// index's collation is NOCASE, and core has none
    /// (`no_like_can_use_an_index_prefix`).
    like_ignores_case: bool,
}

fn read_configuration(conn: &Connection) -> Configured {
    Configured {
        one_plan_per_statement: conn
            .db_config(rusqlite::config::DbConfig::SQLITE_DBCONFIG_ENABLE_QPSG)
            .unwrap(),
        statement_cache_keeps: statement_cache_keeps(conn),
        like_ignores_case: conn
            .query_row("SELECT 'a' LIKE 'A'", [], |row| row.get(0))
            .unwrap(),
    }
}

/// Core opens five kinds of connection that a fact can hold, and each is
/// configured where it is opened (`db::open_connection`,
/// `db::open_in_memory`): the session's, a second connection as the test
/// seams open theirs, the compactor's, the session's read connection (plan
/// 47 CB-45b, opened read-only through the same exit) and an in-memory one.
/// Migrations have no connection of their own: they run on the session's,
/// straight after it opens.
///
/// Four more are opened by product code that no fact can hold: the
/// env-gated second connections of the save path, the repair path and the
/// two task reads, each a local that lives for a statement or two. They
/// open exactly as the second connection here does, and
/// `product_code_opens_a_connection_only_through_db` holds that they have
/// no other way to.
///
/// Which branch of the open this proves depends on where it runs: a
/// session's cache opens by its anchored path, which takes the VFS branch
/// on macOS alone and the plain one on Linux and Windows. No CI lane runs
/// this on macOS, so the VFS branch is not held here: the type the open
/// returns (`db.rs`, `Unconfigured`) and
/// `db::connection_census::the_open_has_one_exit_through_configure` hold it.
#[test]
fn every_connection_core_opens_is_configured() {
    const AS_CORE_CONFIGURES: Configured = Configured {
        one_plan_per_statement: true,
        statement_cache_keeps: 32,
        like_ignores_case: true,
    };
    // The control: what SQLite and rusqlite give a connection nobody
    // configured, so "configured" above is core's doing.
    assert_eq!(
        read_configuration(&Connection::open_in_memory().unwrap()),
        Configured {
            one_plan_per_statement: false,
            statement_cache_keeps: 16,
            like_ignores_case: true,
        }
    );

    let (_tmp, session) = scanned_vault(5);
    session.open_worker_connection_for_tests();
    let mut read = Vec::new();
    {
        let conn = session.conn.lock().unwrap();
        read.push((
            "the session's connection, on which the migrations ran",
            read_configuration(&conn),
        ));
        let second = crate::db::open_connection(
            std::path::Path::new(conn.path().expect("a session's cache is a file")),
            crate::db::Access::ReadWrite,
        )
        .unwrap();
        read.push((
            "a second connection, opened as product code's test seams open theirs",
            read_configuration(&second),
        ));
    }
    {
        let worker = session.worker_conn.lock().unwrap();
        read.push((
            "the compactor's connection",
            read_configuration(worker.as_ref().expect("the compactor's connection is open")),
        ));
    }
    // Plan 47 CB-45b: the read connection, opened read-only through the same
    // exit. It also keeps its temporary tables in memory, a page cache of at
    // most 512 pages, a 250 ms busy timeout, and core's SQL functions, so a
    // statement that names one prepares on it.
    let reader = session
        .with_read_connection_for_tests(|conn| {
            let settings: (i64, i64, i64) = (
                conn.query_row("PRAGMA temp_store", [], |row| row.get(0))
                    .unwrap(),
                conn.query_row("PRAGMA cache_size", [], |row| row.get(0))
                    .unwrap(),
                conn.query_row("PRAGMA busy_timeout", [], |row| row.get(0))
                    .unwrap(),
            );
            let names_a_function =
                conn.prepare("SELECT slate_tree_sort_key(name) FROM files LIMIT 1");
            (read_configuration(conn), settings, names_a_function.is_ok())
        })
        .expect("the session opens its read connection");
    assert_eq!(
        reader.1,
        (2, 512, 250),
        "temp_store MEMORY, 512 pages, 250 ms"
    );
    assert!(
        reader.2,
        "core's SQL functions are registered on the read connection"
    );
    read.push(("the session's read connection", reader.0));
    read.push((
        "an in-memory connection",
        read_configuration(&crate::db::open_in_memory(64).unwrap()),
    ));

    let wrong: Vec<_> = read
        .iter()
        .filter(|(_, configured)| *configured != AS_CORE_CONFIGURES)
        .collect();
    assert!(
        wrong.is_empty(),
        "connections core opened without its configuration: {wrong:#?}"
    );
}

/// #1955 (46-05's red team): the `-wal` limit is on every connection core
/// opens to the cache, not the session's connection alone. A commit cuts
/// the file back only by the limit of the connection that makes it, and the
/// compactor's connection commits too.
#[test]
fn every_connection_core_opens_to_the_cache_bounds_its_wal() {
    fn wal_limit(conn: &Connection) -> i64 {
        conn.pragma_query_value(None, "journal_size_limit", |row| row.get(0))
            .unwrap()
    }
    let (_tmp, session) = scanned_vault(5);
    session.open_worker_connection_for_tests();
    let mut read = Vec::new();
    {
        let conn = session.conn.lock().unwrap();
        read.push(("the session's connection", wal_limit(&conn)));
        let second = crate::db::open_connection(
            std::path::Path::new(conn.path().expect("a session's cache is a file")),
            crate::db::Access::ReadWrite,
        )
        .unwrap();
        read.push((
            "a second connection, opened as product code's test seams open theirs",
            wal_limit(&second),
        ));
    }
    {
        let worker = session.worker_conn.lock().unwrap();
        read.push((
            "the compactor's connection",
            wal_limit(worker.as_ref().expect("the compactor's connection is open")),
        ));
    }
    let reader = session
        .with_read_connection_for_tests(wal_limit)
        .expect("the session opens its read connection");
    read.push((
        "the session's read connection, which never commits",
        reader,
    ));

    let wrong: Vec<_> = read
        .iter()
        .filter(|(_, limit)| *limit != crate::db::WAL_SIZE_LIMIT_BYTES)
        .collect();
    assert!(
        wrong.is_empty(),
        "connections to the cache without the -wal limit of {} bytes: {wrong:#?}",
        crate::db::WAL_SIZE_LIMIT_BYTES
    );
}
