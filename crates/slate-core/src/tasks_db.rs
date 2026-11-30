// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! SQLite storage + query surface for Markdown tasks.
//!
//! Schema lives in `migrations/008_tasks.sql`. Rows are written
//! exclusively by the scanner's slow path (and by `save_text`); the
//! query side serves the Mac Tasks panel + vault-wide review view.

use rusqlite::{Connection, OptionalExtension, Transaction, params};

use crate::VaultError;
use crate::session::{Page, Paging};
use crate::tasks::{TaskItem, extract_tasks};

/// One task plus the file it lives in, for the vault-wide review
/// view. The path + file_name are joined in so the UI doesn't pay a
/// second SQLite roundtrip per row.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TaskWithLocation {
    pub task: TaskItem,
    pub path: String,
    pub file_name: String,
    /// The file's content hash AT SNAPSHOT time (W4-3 adversarial
    /// round 1): task ordinals are only stable for a given source
    /// text, so a toggle from a review row must verify the file has
    /// not changed since the row was read — a stale ordinal would
    /// silently toggle a DIFFERENT task.
    pub content_hash: String,
}

/// Filter shape for `tasks_in_vault`. `None` fields mean "no
/// restriction on this axis." Bounds are inclusive/exclusive per
/// `due_from_ms` / `due_to_ms` naming.
#[derive(Debug, Default, Clone)]
pub struct TaskFilter {
    pub completed: Option<bool>,
    pub due_from_ms: Option<i64>,
    pub due_to_ms: Option<i64>,
    pub priority_at_least: Option<i32>,
}

/// Atomically replace every task row for `file_id` with the tasks
/// parsed from `markdown_source`. Called inside the scanner's slow-
/// path transaction (and `save_text`'s) so the tasks table stays
/// lock-step with headings / links / properties.
pub(crate) fn replace_tasks_for_file(
    tx: &Transaction,
    file_id: i64,
    markdown_source: &str,
) -> Result<(), VaultError> {
    tx.execute("DELETE FROM tasks WHERE file_id = ?1", params![file_id])?;
    let tasks = extract_tasks(markdown_source);
    if tasks.is_empty() {
        return Ok(());
    }
    let mut stmt = tx.prepare_cached(
        "INSERT INTO tasks (
            file_id, ordinal, text, status_char, completed,
            due_ms, scheduled_ms, priority, recurrence, line, byte_offset,
            checkbox_start_byte, checkbox_end_byte
        ) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13)",
    )?;
    for task in tasks {
        stmt.execute(params![
            file_id,
            task.ordinal as i64,
            task.text,
            task.status_char.to_string(),
            task.completed as i64,
            task.due_ms,
            task.scheduled_ms,
            task.priority,
            task.recurrence,
            task.line as i64,
            task.byte_offset as i64,
            task.checkbox_start_byte as i64,
            task.checkbox_end_byte as i64,
        ])?;
    }
    Ok(())
}

/// Fetch every task in a file in document order. Empty result if
/// the path isn't indexed yet — same shape as `outgoing_links`.
pub(crate) fn tasks_for_file(conn: &Connection, path: &str) -> Result<Vec<TaskItem>, VaultError> {
    // ONE read snapshot for the id lookup and the rows (design
    // audit, post-round-41): SQLite recycles rowids, so between two
    // autocommit reads another process can delete this file's row
    // and a NEW file's row can land on the same id — the rows query
    // would then serve a DIFFERENT file's tasks under this path's
    // name. Same posture as `note_tasks_bounded` (round 33).
    let tx = conn.unchecked_transaction()?;
    // `.optional()`, not `.ok()` (adversarial round 3): only a
    // missing row means "not indexed" — corruption or schema skew
    // must surface as an error, never as a task-free file.
    let file_id: Option<i64> = tx
        .query_row(
            "SELECT id FROM files WHERE path = ?1",
            params![path],
            |row| row.get(0),
        )
        .optional()?;
    let Some(file_id) = file_id else {
        return Ok(Vec::new());
    };
    // Test-only seam: lets a regression commit through a SECOND
    // connection between the id lookup and the row read, proving
    // the two cannot tear apart.
    if std::env::var_os("SLATE_TEST_TORN_FILE_TASKS")
        .is_some_and(|trigger| path.contains(trigger.to_string_lossy().as_ref()))
        && let Some(db_path) = conn.path()
        && let Ok(other) =
            crate::db::open_connection(std::path::Path::new(db_path), crate::db::Access::ReadWrite)
    {
        let _ = other.execute(
            "UPDATE tasks SET text = 'torn-by-second-connection', completed = 1
             WHERE file_id = ?1",
            params![file_id],
        );
    }
    let mut stmt = tx.prepare_cached(
        "SELECT ordinal, text, status_char, completed,
                due_ms, scheduled_ms, priority, recurrence, line, byte_offset,
                checkbox_start_byte, checkbox_end_byte
         FROM tasks WHERE file_id = ?1
         ORDER BY ordinal ASC",
    )?;
    let rows = stmt.query_map(params![file_id], row_to_task)?;
    let mut out = Vec::new();
    for r in rows {
        out.push(r?);
    }
    Ok(out)
}

/// Bounded per-file task read for the panel (W4-3, the W4-2 round-10
/// posture): the LIMIT lives in SQL so a task-dense note never
/// materializes an unbounded `Vec` before a UI display cap can
/// apply, and the true totals ride alongside so the header can say
/// "N open of M tasks" past the cap.
///
/// OPEN tasks first (adversarial round 1): the panel displays Open
/// then Done, so a document-order LIMIT would let a note whose first
/// N tasks are completed spend the entire display budget on finished
/// work and hide every actionable row. Each group reads in document
/// order via its own PK-ordered scan — no temp sort on adversarial
/// task counts.
///
/// The file's `content_hash` rides alongside (adversarial round 2):
/// panel rows are snapshots, and a toggle against a row read before
/// a save must be able to prove its ordinals still name the same
/// tasks. Unknown paths return an empty hash with the empty page.
pub(crate) fn note_tasks_bounded(
    conn: &Connection,
    path: &str,
    limit: u32,
) -> Result<(Vec<TaskItem>, u32, u32, String), VaultError> {
    // ONE read snapshot for hash + rows + totals (adversarial round
    // 33): these are separate statements, and another PROCESS can
    // commit between autocommit reads — pairing an old content_hash
    // with new task offsets would defeat the exact hash/offset
    // identity premise the hash exists to serve. A deferred read
    // transaction pins every statement below to a single database
    // snapshot; the session mutex only excludes THIS session's
    // writers. `unchecked_transaction` because only a shared borrow
    // is available — no nesting is possible on this connection while
    // the session mutex is held.
    let tx = conn.unchecked_transaction()?;
    // Test-only seam: lets a regression commit through a SECOND
    // connection between this snapshot's establishment and the row
    // reads, proving the page cannot tear.
    let torn_probe = std::env::var_os("SLATE_TEST_TORN_NOTE_READ")
        .filter(|trigger| path.contains(trigger.to_string_lossy().as_ref()));
    // `.optional()`, not `.ok()` (adversarial round 3): `.ok()`
    // collapsed EVERY SQLite failure — corruption, schema skew, type
    // errors — into "no tasks in this note", bypassing the panel's
    // read-fault surface entirely. Only a genuinely missing row is
    // the empty page.
    let file_row: Option<(i64, String)> = tx
        .query_row(
            "SELECT id, content_hash FROM files WHERE path = ?1",
            params![path],
            |row| Ok((row.get(0)?, row.get(1)?)),
        )
        .optional()?;
    let Some((file_id, content_hash)) = file_row else {
        return Ok((Vec::new(), 0, 0, String::new()));
    };
    if torn_probe.is_some()
        && let Some(db_path) = conn.path()
        && let Ok(other) =
            crate::db::open_connection(std::path::Path::new(db_path), crate::db::Access::ReadWrite)
    {
        // Plan 43 PR 21a (design §3.5): migration 040's change-feed
        // triggers call Slate's feed functions, so a connection without
        // them cannot change `content_hash`. The seam registers them, and
        // asserts that its racing commit landed — a seam whose write fails
        // silently would leave the fact it serves passing without its race.
        crate::db::register_connection_functions(&other)
            .expect("torn-read seam: Slate's SQL functions register");
        let torn = other
            .execute(
                "UPDATE files SET content_hash = 'torn-by-second-connection' WHERE path = ?1",
                params![path],
            )
            .expect("torn-read seam: the second connection's hash rewrite lands");
        assert_eq!(torn, 1, "torn-read seam: the hash rewrite names the file");
        other
            .execute(
                "DELETE FROM tasks WHERE file_id = (SELECT id FROM files WHERE path = ?1)",
                params![path],
            )
            .expect("torn-read seam: the second connection's task deletion lands");
    }
    let mut stmt = tx.prepare_cached(
        "SELECT ordinal, text, status_char, completed,
                due_ms, scheduled_ms, priority, recurrence, line, byte_offset,
                checkbox_start_byte, checkbox_end_byte
         FROM tasks WHERE file_id = ?1 AND completed = ?2
         ORDER BY ordinal ASC
         LIMIT ?3",
    )?;
    let mut out = Vec::new();
    for completed in [0i64, 1] {
        let remaining = limit.saturating_sub(out.len() as u32);
        if remaining == 0 {
            break;
        }
        let rows = stmt.query_map(params![file_id, completed, remaining], row_to_task)?;
        for r in rows {
            out.push(r?);
        }
    }
    drop(stmt);
    let (total, open_total): (i64, i64) = tx.query_row(
        "SELECT COUNT(*), COUNT(*) FILTER (WHERE completed = 0)
         FROM tasks WHERE file_id = ?1",
        params![file_id],
        |row| Ok((row.get(0)?, row.get(1)?)),
    )?;
    Ok((
        out,
        total.max(0) as u32,
        open_total.max(0) as u32,
        content_hash,
    ))
}

/// Vault-wide paged task query. Order:
/// `(due_ms ASC NULLS LAST, priority DESC NULLS LAST, file path, ordinal)`
/// so overdue/today/soon surface first, then prioritised, then
/// alphabetically for stable per-file scanning.
pub(crate) fn tasks_in_vault(
    conn: &Connection,
    filter: TaskFilter,
    paging: Paging,
) -> Result<Page<TaskWithLocation>, VaultError> {
    let limit = paging.limit.clamp(1, 1000);

    // Cursor format encodes the full sort tuple so paging is
    // exact even when many rows share a due date:
    //   "<due_ms_or_X>|<priority_or_X>|<path>|<ordinal>"
    // X marks NULL so it sorts after every populated value (we
    // explicitly invert the comparison server-side so NULL → infinity
    // for due/priority).
    let cursor = paging.cursor.as_deref().and_then(parse_cursor);

    // Build the WHERE clause incrementally so we only pay for the
    // filters the caller actually supplied. Indexed columns
    // (completed, due_ms) are pulled into the clause first so SQLite's
    // optimiser can pick the right index.
    let mut where_parts: Vec<String> = Vec::new();
    let mut params_dyn: Vec<Box<dyn rusqlite::ToSql>> = Vec::new();
    if let Some(c) = filter.completed {
        where_parts.push("t.completed = ?".to_string());
        params_dyn.push(Box::new(c as i64));
    }
    if let Some(from) = filter.due_from_ms {
        where_parts.push("t.due_ms >= ?".to_string());
        params_dyn.push(Box::new(from));
    }
    if let Some(to) = filter.due_to_ms {
        where_parts.push("t.due_ms < ?".to_string());
        params_dyn.push(Box::new(to));
    }
    if let Some(p) = filter.priority_at_least {
        where_parts.push("t.priority IS NOT NULL AND t.priority >= ?".to_string());
        params_dyn.push(Box::new(p));
    }
    if let Some((due_key, prio_key, path_key, ord_key)) = cursor.clone() {
        // Re-express the multi-column ordering as a single tuple
        // comparison. SQLite supports the `(a, b, ...) > (?, ?, ...)`
        // shape but only for plain ascending; our ordering mixes
        // ascending and descending with explicit NULL placement, so
        // we encode each axis as a sortable surrogate via IFNULL.
        //
        // The IFNULL sentinels MUST be literals (not parameters)
        // to match the literal expressions in `idx_tasks_sort`
        // (migration 010). Otherwise the planner falls back to a
        // temp-btree sort.
        //
        // Sentinel choices:
        //   - due_ms (ASC NULLS LAST):  i64::MAX  — never negated.
        //   - priority (DESC NULLS LAST): i32::MIN as i64 so the
        //     negation trick in the cursor predicate stays inside
        //     i64 range (`-i64::MIN` overflows; `-(i32::MIN as i64)`
        //     is `i32::MAX + 1`, safe).
        //
        // `COLLATE BINARY` on f.path matches the ORDER BY collation
        // so the cursor advance is byte-precise even if SQLite's
        // default collation for the column changes in a future
        // migration (mirrors the defence in `files_with_property`).
        where_parts.push(
            "(IFNULL(t.due_ms, 9223372036854775807), \
              -IFNULL(t.priority, -2147483648), \
              f.path COLLATE BINARY, t.ordinal) > (?, ?, ? COLLATE BINARY, ?)"
                .to_string(),
        );
        params_dyn.push(Box::new(due_key));
        params_dyn.push(Box::new(-prio_key));
        params_dyn.push(Box::new(path_key));
        params_dyn.push(Box::new(ord_key));
    }

    let where_clause = if where_parts.is_empty() {
        String::new()
    } else {
        format!("WHERE {}", where_parts.join(" AND "))
    };

    // The COUNT(*) subquery uses the SAME `t` / `f` aliases as the
    // outer query so its inner `WHERE t.completed = ?` etc. resolve
    // to the inner tasks / files rows — not the outer ones. With
    // distinct aliases (`t2`/`f2`) the subquery's WHERE would silently
    // become correlated to the outer row, producing wildly wrong
    // totals when any filter is active (Codoki PR 134, High).
    // SQL scoping shadows the outer aliases inside the subquery so
    // this is unambiguous; the `count_where` snippet binds against
    // these inner aliases.
    // The IFNULL sentinels in the ORDER BY are LITERAL constants
    // rather than `?` parameters so the expression-index from
    // migration 010 (`idx_tasks_sort`) can satisfy the sort
    // directly — SQLite's planner matches expression indexes only
    // against literal expressions, not parameter-bound ones (#145).
    // The literals MUST stay in lock-step with the index definition;
    // changing one without the other silently regresses the plan
    // back to `USE TEMP B-TREE FOR ORDER BY`.
    //
    // Same `t`/`f` aliases as the outer query inside the COUNT(*)
    // subquery — `tasks t` shadows the outer alias, so the inner
    // WHERE binds against the inner rows, not the outer row
    // (Codoki PR #134 High regression fix).
    const DUE_NULL_SENTINEL: i64 = i64::MAX;
    const PRIORITY_NULL_SENTINEL: i64 = i32::MIN as i64;
    // `text` and `recurrence` are DISPLAY-BOUNDED here (adversarial
    // round 4): the LIMIT bounds row COUNT, but a valid indexed task
    // line can approach the per-file byte ceiling, and a vault-wide
    // page spans many files — 200 exact rows could marshal gigabytes
    // through SQLite → Rust → FFI → host before any display ceiling
    // applies. Identity fields (ordinal, status, offsets, hash) stay
    // exact — toggling and scrolling never read the text. substr
    // bounds CHARS inside SQLite so the full text is never
    // materialized; `bound_snippet` re-bounds BYTES on the way out
    // (the links-panel snippet ceiling, shared).
    let sql = format!(
        "SELECT f.path, f.name, f.content_hash,
                t.ordinal, substr(t.text, 1, {snippet_chars}), t.status_char, t.completed,
                t.due_ms, t.scheduled_ms, t.priority, substr(t.recurrence, 1, {snippet_chars}),
                t.line, t.byte_offset, t.checkbox_start_byte, t.checkbox_end_byte,
                (SELECT COUNT(*) FROM tasks t JOIN files f ON f.id = t.file_id {count_where}) AS total_filtered
         FROM tasks t
         JOIN files f ON f.id = t.file_id
         {where_clause}
         ORDER BY IFNULL(t.due_ms, {due_sentinel}) ASC,
                  IFNULL(t.priority, {prio_sentinel}) DESC,
                  f.path COLLATE BINARY ASC,
                  t.ordinal ASC
         LIMIT ?",
        snippet_chars = crate::links_db::MAX_LINK_SNIPPET_BYTES,
        count_where = build_count_where(&filter),
        where_clause = where_clause,
        due_sentinel = DUE_NULL_SENTINEL,
        prio_sentinel = PRIORITY_NULL_SENTINEL,
    );

    // Build the count-where bindings (same shape as the main WHERE
    // minus the cursor) so the COUNT(*) subquery sees the same
    // filters and returns a stable total across pages.
    let mut count_params: Vec<Box<dyn rusqlite::ToSql>> = Vec::new();
    if let Some(c) = filter.completed {
        count_params.push(Box::new(c as i64));
    }
    if let Some(from) = filter.due_from_ms {
        count_params.push(Box::new(from));
    }
    if let Some(to) = filter.due_to_ms {
        count_params.push(Box::new(to));
    }
    if let Some(p) = filter.priority_at_least {
        count_params.push(Box::new(p));
    }

    // SQL parameters must be supplied in textual order. The COUNT(*)
    // subquery is positioned BEFORE the outer WHERE in the SQL we
    // built, so its filter parameters bind first. Then the outer
    // filter parameters. Then `limit + 1` (paging "+1 trick" for
    // has_more detection). The IFNULL sort sentinels are now SQL
    // literals (see the migration-010 commentary above), so they
    // don't appear in the parameter list.
    let mut bound: Vec<Box<dyn rusqlite::ToSql>> = Vec::new();
    bound.extend(count_params);
    bound.extend(params_dyn);
    bound.push(Box::new((limit as i64) + 1));

    let mut stmt = conn.prepare_cached(&sql)?;
    let bound_refs: Vec<&dyn rusqlite::ToSql> = bound.iter().map(|b| b.as_ref()).collect();
    let mut total_filtered: u64 = 0;
    let rows: Vec<TaskWithLocation> = stmt
        .query_map(rusqlite::params_from_iter(bound_refs.iter()), |row| {
            let path: String = row.get(0)?;
            let name: String = row.get(1)?;
            let content_hash: String = row.get(2)?;
            let item = TaskItem {
                ordinal: row.get::<_, i64>(3)? as u32,
                text: crate::links_db::bound_snippet(row.get(4)?),
                status_char: row.get::<_, String>(5)?.chars().next().unwrap_or(' '),
                completed: row.get::<_, i64>(6)? != 0,
                due_ms: row.get(7)?,
                scheduled_ms: row.get(8)?,
                priority: row.get::<_, Option<i64>>(9)?.map(|p| p as i32),
                recurrence: row
                    .get::<_, Option<String>>(10)?
                    .map(crate::links_db::bound_snippet),
                line: row.get::<_, i64>(11)? as u32,
                byte_offset: row.get::<_, i64>(12)? as u32,
                checkbox_start_byte: row.get::<_, i64>(13)? as u32,
                checkbox_end_byte: row.get::<_, i64>(14)? as u32,
            };
            let count: i64 = row.get(15)?;
            total_filtered = count as u64;
            Ok(TaskWithLocation {
                task: item,
                path,
                file_name: name,
                content_hash,
            })
        })?
        .collect::<Result<Vec<_>, _>>()?;

    // If the paged query returned zero rows (cursor lands past the
    // last match), the COUNT(*) subquery's row was never observed.
    // Re-fetch the total via a dedicated count query.
    if rows.is_empty() {
        let count_sql = format!(
            "SELECT COUNT(*) FROM tasks t JOIN files f ON f.id = t.file_id {}",
            build_count_where(&filter),
        );
        let mut count_stmt = conn.prepare_cached(&count_sql)?;
        let mut count_args: Vec<Box<dyn rusqlite::ToSql>> = Vec::new();
        if let Some(c) = filter.completed {
            count_args.push(Box::new(c as i64));
        }
        if let Some(from) = filter.due_from_ms {
            count_args.push(Box::new(from));
        }
        if let Some(to) = filter.due_to_ms {
            count_args.push(Box::new(to));
        }
        if let Some(p) = filter.priority_at_least {
            count_args.push(Box::new(p));
        }
        let count_refs: Vec<&dyn rusqlite::ToSql> = count_args.iter().map(|b| b.as_ref()).collect();
        total_filtered = count_stmt
            .query_row(rusqlite::params_from_iter(count_refs.iter()), |row| {
                row.get::<_, i64>(0)
            })? as u64;
    }

    let has_more = rows.len() > limit as usize;
    let items: Vec<TaskWithLocation> = rows.into_iter().take(limit as usize).collect();
    let next_cursor = if has_more {
        items.last().map(|row| {
            format_cursor(
                row.task.due_ms,
                row.task.priority,
                &row.path,
                row.task.ordinal,
            )
        })
    } else {
        None
    };
    Ok(Page {
        items,
        next_cursor,
        total_filtered,
    })
}

fn build_count_where(filter: &TaskFilter) -> String {
    let mut parts: Vec<&'static str> = Vec::new();
    if filter.completed.is_some() {
        parts.push("t.completed = ?");
    }
    if filter.due_from_ms.is_some() {
        parts.push("t.due_ms >= ?");
    }
    if filter.due_to_ms.is_some() {
        parts.push("t.due_ms < ?");
    }
    if filter.priority_at_least.is_some() {
        parts.push("t.priority IS NOT NULL AND t.priority >= ?");
    }
    if parts.is_empty() {
        String::new()
    } else {
        format!("WHERE {}", parts.join(" AND "))
    }
}

fn row_to_task(row: &rusqlite::Row) -> rusqlite::Result<TaskItem> {
    Ok(TaskItem {
        ordinal: row.get::<_, i64>(0)? as u32,
        text: row.get(1)?,
        status_char: row.get::<_, String>(2)?.chars().next().unwrap_or(' '),
        completed: row.get::<_, i64>(3)? != 0,
        due_ms: row.get(4)?,
        scheduled_ms: row.get(5)?,
        priority: row.get::<_, Option<i64>>(6)?.map(|p| p as i32),
        recurrence: row.get(7)?,
        line: row.get::<_, i64>(8)? as u32,
        byte_offset: row.get::<_, i64>(9)? as u32,
        checkbox_start_byte: row.get::<_, i64>(10)? as u32,
        checkbox_end_byte: row.get::<_, i64>(11)? as u32,
    })
}

/// Encode the full sort tuple into a single cursor string so a
/// paged caller can pick up exactly where the previous page
/// stopped. NULL due/priority sort last; the encoding uses sentinel
/// strings ("X") rather than a numeric placeholder so the server
/// can route them through `IFNULL` to the same i64 sentinels used
/// in the ORDER BY.
fn format_cursor(due_ms: Option<i64>, priority: Option<i32>, path: &str, ordinal: u32) -> String {
    let d = due_ms
        .map(|x| x.to_string())
        .unwrap_or_else(|| "X".to_string());
    let p = priority
        .map(|x| x.to_string())
        .unwrap_or_else(|| "X".to_string());
    format!("{d}|{p}|{path}|{ordinal}")
}

fn parse_cursor(s: &str) -> Option<(i64, i64, String, i64)> {
    // The path component may legally contain `|` (e.g. a filename
    // with a literal pipe). Parse from the left for `due` and
    // `priority`, then from the right for `ordinal`, so the
    // remainder lands in `path` verbatim.
    let (due_part, rest) = s.split_once('|')?;
    let (prio_part, rest) = rest.split_once('|')?;
    let (path_part, ord_part) = rest.rsplit_once('|')?;
    let due = if due_part == "X" {
        i64::MAX
    } else {
        due_part.parse().ok()?
    };
    // Matches the server-side IFNULL sentinel: NULL priorities
    // collapse to `i32::MIN as i64` so the negation in the cursor
    // predicate stays inside i64 range.
    let prio = if prio_part == "X" {
        i32::MIN as i64
    } else {
        prio_part.parse::<i32>().ok()? as i64
    };
    let ord: i64 = ord_part.parse().ok()?;
    Some((due, prio, path_part.to_string(), ord))
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Adversarial round 3: `.ok()` on the file lookup collapsed
    /// EVERY SQLite failure into a successful empty page, so
    /// corruption or schema skew read as "No tasks in this note"
    /// instead of surfacing through the panel's read-fault path. A
    /// connection with no schema at all must be an error, never an
    /// empty result.
    #[test]
    fn broken_schemas_error_instead_of_reading_as_task_free() {
        let conn = Connection::open_in_memory().expect("in-memory db");

        assert!(note_tasks_bounded(&conn, "a.md", 10).is_err());
        assert!(tasks_for_file(&conn, "a.md").is_err());
    }
}
