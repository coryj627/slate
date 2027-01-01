// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! `VaultSession` tests — full_text_search and FTS index lifecycle.
//!
//! Extracted from `crates/slate-core/src/session.rs` as part of #272.

#![allow(clippy::too_many_lines)]

use super::common::*;
use super::*;

/// Core's sentence for a search its full-text index refuses as a query
/// (the owner, 2026-11-20: "Plain words. Please change it."). The facts
/// below hold core to this literal; `a11y::SEARCH_QUERY_UNREADABLE` is
/// pinned to it in a11y's own tests.
const REFUSED: &str = "Check the quotes, symbols and operators in your search.";

/// The message of the `InvalidQuery` a search is refused with, or a panic
/// that names the query, the scope and what came back instead.
fn refusal_message(session: &VaultSession, query: &str, scope: &crate::SearchScope) -> String {
    match session.full_text_search(query, scope, &CancelToken::new()) {
        Err(VaultError::InvalidQuery { message }) => message,
        other => panic!("{query:?} at {scope:?}: expected InvalidQuery, got {other:?}"),
    }
}

/// A vault whose one note sits under `notes/` and carries `#project`, so
/// the Vault, Folder and Tag scopes all reach the full-text index.
fn refusal_vault() -> (tempfile::TempDir, VaultSession) {
    let (tmp, session) = make_vault(|p| {
        p.write_file("notes/a.md", b"alpha beta gamma #project")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    (tmp, session)
}

fn every_search_scope() -> [crate::SearchScope; 3] {
    [
        crate::SearchScope::Vault,
        crate::SearchScope::Folder("notes".into()),
        crate::SearchScope::Tag("project".into()),
    ]
}

#[test]
fn full_text_search_maps_fts5_syntax_errors_to_invalid_query() {
    // Audit-#88-B3 regression: previously a user-supplied FTS5
    // syntax error surfaced as `VaultError::Db`, which is
    // indistinguishable from a corrupt cache.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/a.md", b"some content").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    // Unbalanced quote: FTS5's parser refuses it ("unterminated
    // string"), and the reader hears core's sentence, not SQLite's text.
    assert_eq!(
        refusal_message(&session, "unbalanced\"", &crate::SearchScope::Vault),
        REFUSED
    );
}

/// Every kind of query FTS5 refuses that #2026 leaves refused says core's
/// one plain sentence, at every scope: SQLite's own refusal text (and the
/// query it quoted) never reaches the reader. Each is an operator with
/// nothing to join, an open quote or NEAR group, a group with an operator
/// beside a word, or past FTS5's depth. Ordinary text with a symbol in it
/// runs (`ordinary_text_with_a_symbol_runs_at_every_scope`), and so do
/// brackets around plain words, however deep.
#[test]
fn every_query_fts5_refuses_says_cores_sentence() {
    let (_tmp, session) = refusal_vault();
    // FTS5's parser stack holds fewer than 100 nested groups, and its
    // expression tree is at most 256 deep (step 0: 50 and 200 run).
    let nested = format!("{}alpha OR beta{}", "(".repeat(100), ")".repeat(100));
    let chain = format!("alpha{}", " NOT beta".repeat(300));
    let queries: Vec<&str> = vec![
        // An operator with nothing to join, an open NEAR, a NEAR distance
        // below zero.
        "AND",
        "foo AND",
        "NOT foo",
        "foo AND OR bar",
        "NEAR(alpha beta",
        "NEAR(alpha beta, -1)",
        // A quote left open, at either end.
        "unbalanced\"",
        "\"unbalanced",
        // A group with an operator in it, beside a word.
        "(alpha OR beta) gamma",
        // Past the parser's depth, and past the expression tree's.
        &nested,
        &chain,
    ];
    for scope in every_search_scope() {
        for query in &queries {
            assert_eq!(
                refusal_message(&session, query, &scope),
                REFUSED,
                "{query:?} at {scope:?}"
            );
        }
    }
}

/// A NEAR distance that is not a number: FTS5 refuses it as a query
/// ("expected integer, got …"), so it says core's sentence, not a database
/// error. A colon, a hyphen, a date or a link is plain text (#2026).
#[test]
fn a_near_distance_that_is_not_a_number_is_refused_as_a_query() {
    let (_tmp, session) = refusal_vault();
    for scope in every_search_scope() {
        for query in ["NEAR(alpha, beta)", "NEAR(alpha beta, x)"] {
            assert_eq!(
                refusal_message(&session, query, &scope),
                REFUSED,
                "{query:?} at {scope:?}"
            );
        }
    }
}

/// A damaged full-text index is a database error, never a refused query:
/// FTS5's corruption texts begin "fts5:" as some of its parse failures do,
/// and a reader told to check a search that is fine would edit it forever.
#[test]
fn a_damaged_full_text_index_is_a_database_error_not_a_refused_query() {
    let (_tmp, session) = refusal_vault();
    assert_eq!(fts_match_count(&session, "alpha"), 1, "premise: indexed");
    {
        let conn = session.conn.lock().unwrap();
        // FTS5 keeps its averages at id 1 and its structure record at id
        // 10 (FTS5_AVERAGES_ROWID, FTS5_STRUCTURE_ROWID); the leaves have
        // larger ids.
        let zeroed = conn
            .execute(
                "UPDATE files_fts_data SET block = X'0000000000000000' WHERE id > 10",
                [],
            )
            .unwrap();
        assert!(zeroed > 0, "premise: the index has leaves to damage");
    }
    for scope in every_search_scope() {
        match session.full_text_search("alpha", &scope, &CancelToken::new()) {
            Err(error @ VaultError::Db(_)) => {
                let detail = crate::a11y::vault_error_detail(&error);
                assert!(detail.contains("corruption"), "{scope:?}: {detail}");
            }
            other => panic!("{scope:?}: a damaged index must be Db, got {other:?}"),
        }
    }
}

/// A damaged database schema is a database error, never a refused query,
/// though SQLite's message for it says "syntax error": the cached search
/// statement is re-prepared inside the step after the schema changes, and
/// the damaged `sqlite_schema` row fails that with SQLITE_CORRUPT
/// ("malformed database schema (extra) - near ",": syntax error").
#[test]
fn a_damaged_database_schema_is_a_database_error_not_a_refused_query() {
    let (_tmp, session) = refusal_vault();
    for scope in every_search_scope() {
        assert!(
            session
                .full_text_search("alpha", &scope, &CancelToken::new())
                .is_ok(),
            "premise: {scope:?} runs and its statement is cached"
        );
    }
    {
        let conn = session.conn.lock().unwrap();
        conn.execute_batch("CREATE TABLE extra(x)").unwrap();
        let version: i64 = conn
            .query_row("PRAGMA schema_version", [], |row| row.get(0))
            .unwrap();
        conn.execute_batch(&format!(
            "PRAGMA writable_schema=ON;
             UPDATE sqlite_schema SET sql = 'CREATE TABLE extra(x,,y)' WHERE name = 'extra';
             PRAGMA schema_version={};
             PRAGMA writable_schema=OFF;",
            version + 1
        ))
        .unwrap();
    }
    for scope in every_search_scope() {
        match session.full_text_search("alpha", &scope, &CancelToken::new()) {
            Err(error @ VaultError::Db(_)) => {
                let detail = crate::a11y::vault_error_detail(&error);
                assert!(detail.contains("malformed"), "{scope:?}: {detail}");
            }
            other => panic!("{scope:?}: a damaged schema must be Db, got {other:?}"),
        }
    }
}

/// A vault whose notes hold the words, symbols and tags the query forms
/// below read, so that two readings of one query could answer differently.
fn reads_vault() -> (tempfile::TempDir, VaultSession) {
    vault_of(&[
        ("notes/a.md", "alpha beta gamma #project"),
        ("notes/b.md", "beta alpha foo bar caf\u{e9} near and or"),
        (
            "notes/c.md",
            "foo_bar \u{201c}curly\u{201d} well-known don't https://example.com",
        ),
    ])
}

/// A vault of `(path, text)` notes, scanned.
fn vault_of(notes: &[(&str, &str)]) -> (tempfile::TempDir, VaultSession) {
    let (tmp, session) = make_vault(|p| {
        for (path, text) in notes {
            p.write_file(path, text.as_bytes()).unwrap();
        }
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    (tmp, session)
}

/// What FTS5 itself answers for `query` over the whole vault: each row's
/// path and snippet, in path order. A query FTS5 refuses is a panic.
fn fts5_answer(session: &VaultSession, query: &str) -> Vec<(String, String)> {
    let conn = session.conn.lock().unwrap();
    let mut statement = conn
        .prepare(
            "SELECT files.path, snippet(files_fts, 0, ?2, ?3, '…', 12)
             FROM files_fts
             JOIN files ON files.id = files_fts.rowid
             WHERE files_fts MATCH ?1",
        )
        .unwrap();
    let mut answer = statement
        .query_map(
            rusqlite::params![query, crate::SNIPPET_HIT_START, crate::SNIPPET_HIT_END],
            |row| Ok((row.get::<_, String>(0)?, row.get::<_, String>(1)?)),
        )
        .unwrap()
        .collect::<Result<Vec<_>, _>>()
        .unwrap_or_else(|error| panic!("{query:?}: FTS5 refuses it: {error}"));
    answer.sort();
    answer
}

/// Each row's path and snippet in a search's answer, in path order.
fn answer_of(result: crate::QueryResultSet) -> Vec<(String, String)> {
    let mut answer: Vec<(String, String)> = result
        .rows
        .into_iter()
        .map(|row| (row.path, row.snippet))
        .collect();
    answer.sort();
    answer
}

/// FTS5 runs these queries, which step 0 saw it read, and each still
/// answers as FTS5 reads it (#2026): an operator, a prefix, a phrase, a
/// word, a symbol inside double quotes, a group, and the parser's and the
/// expression tree's depth within their limits. Over the whole vault the
/// search gives FTS5's own rows and snippets; the Folder and Tag scopes
/// run.
#[test]
fn every_query_fts5_reads_still_runs() {
    let (_tmp, session) = reads_vault();
    let nested = format!("{}alpha{}", "(".repeat(50), ")".repeat(50));
    let chain = format!("alpha{}", " NOT beta".repeat(200));
    for query in [
        "NEAR",
        "NEAR(alpha beta)",
        "NEAR(alpha beta, 99999999999)",
        "foo*",
        "^alpha",
        "foo + bar",
        "foo_bar",
        "caf\u{e9}",
        "\u{201c}curly\u{201d}",
        "\"alpha beta\"",
        // A text FTS5 refuses runs once its words are in double quotes, and
        // searches the note text.
        "\"#project\"",
        "\"don't\"",
        "\"well-known\"",
        "\"https://example.com\"",
        "alpha AND beta",
        "alpha OR beta",
        "alpha NOT beta",
        "(alpha OR foo) AND beta",
        "and",
        "near",
        "or alpha",
        &nested,
        &chain,
    ] {
        let answer = session
            .full_text_search(query, &crate::SearchScope::Vault, &CancelToken::new())
            .unwrap_or_else(|error| panic!("{query:?}: {error:?}"));
        assert_eq!(answer_of(answer), fts5_answer(&session, query), "{query:?}");
        for scope in every_search_scope() {
            assert!(
                session
                    .full_text_search(query, &scope, &CancelToken::new())
                    .is_ok(),
                "{query:?} at {scope:?}"
            );
        }
    }
}

// --- Plain text and tags in a typed query (#2026) ---

/// The paths a search finds, in its order, or a panic that names the
/// query, the scope and what came back instead.
fn found(session: &VaultSession, query: &str, scope: &crate::SearchScope) -> Vec<String> {
    match session.full_text_search(query, scope, &CancelToken::new()) {
        Ok(result) => result.rows.into_iter().map(|row| row.path).collect(),
        Err(error) => panic!("{query:?} at {scope:?}: expected rows, got {error:?}"),
    }
}

/// [`found`] over the whole vault, in path order.
fn found_in_vault(session: &VaultSession, query: &str) -> Vec<String> {
    let mut paths = found(session, query, &crate::SearchScope::Vault);
    paths.sort();
    paths
}

/// The owner's tag answer (2026-12-24): `#project` in a typed query finds
/// the notes tagged #project, by the Tag scope's own predicate, and not a
/// note that only holds the word. The issue's own fact: one result.
#[test]
fn a_tag_finds_the_one_note_tagged_with_it() {
    let (_tmp, session) = vault_of(&[
        ("notes/tagged.md", "a plan #project"),
        ("notes/untagged.md", "the project without its tag"),
    ]);
    let result = session
        .full_text_search("#project", &crate::SearchScope::Vault, &CancelToken::new())
        .unwrap_or_else(|error| panic!("#project: {error:?}"));
    let paths: Vec<&str> = result.rows.iter().map(|row| row.path.as_str()).collect();
    assert_eq!(paths, vec!["notes/tagged.md"]);
    // A tag alone asks no words of the index, so its rows are the Tag
    // scope's empty search's: no snippet, score 0, path order.
    assert_eq!(result.rows[0].snippet, "");
    assert_eq!(result.rows[0].score, 0.0);
    assert_eq!(result.summary, "Search returned 1 result.");
}

/// `#project budget` is the tag AND the word in the text.
#[test]
fn a_tag_and_a_word_find_the_tagged_notes_holding_the_word() {
    let (_tmp, session) = vault_of(&[
        ("notes/both.md", "#project budget here"),
        ("notes/tag_only.md", "#project other text"),
        ("notes/word_only.md", "budget without the tag"),
    ]);
    let result = session
        .full_text_search(
            "#project budget",
            &crate::SearchScope::Vault,
            &CancelToken::new(),
        )
        .unwrap_or_else(|error| panic!("#project budget: {error:?}"));
    let paths: Vec<&str> = result.rows.iter().map(|row| row.path.as_str()).collect();
    assert_eq!(paths, vec!["notes/both.md"]);
    assert!(result.rows[0].snippet.contains(crate::SNIPPET_HIT_START));
    assert!(result.rows[0].snippet.contains("budget"));
}

/// `"#project"` in double quotes searches the note text, not the tag: it
/// finds the note that holds the word and carries no tag, where `#project`
/// finds nothing in this vault.
#[test]
fn a_quoted_tag_searches_the_note_text() {
    let (_tmp, session) = vault_of(&[("notes/text.md", "the project word, with no tag")]);
    assert_eq!(
        found_in_vault(&session, "\"#project\""),
        vec!["notes/text.md"]
    );
    assert!(found_in_vault(&session, "#project").is_empty());
}

/// A tag finds a note tagged with a nested child of it (`#project/sub`),
/// as the Tag scope does, and not one whose tag only starts with the same
/// letters (`#projects`). The nested tag finds its own note.
#[test]
fn a_tag_finds_the_notes_tagged_with_a_nested_child() {
    let (_tmp, session) = vault_of(&[
        ("notes/child.md", "work #project/sub done"),
        ("notes/sibling.md", "work #projects done"),
    ]);
    assert_eq!(found_in_vault(&session, "#project"), vec!["notes/child.md"]);
    assert_eq!(
        found_in_vault(&session, "#project/sub"),
        vec!["notes/child.md"]
    );
}

/// Under a Tag scope, a tag in the query is a second tag the note needs.
#[test]
fn a_tag_in_a_tag_scoped_search_needs_both_tags() {
    let (_tmp, session) = vault_of(&[
        ("notes/both.md", "#project #area here"),
        ("notes/one.md", "#project only"),
    ]);
    assert_eq!(
        found(
            &session,
            "#project",
            &crate::SearchScope::Tag("area".into())
        ),
        vec!["notes/both.md"]
    );
}

/// A tag joins a search with AND. Beside AND, OR or NOT, or inside a group
/// with an operator or a NEAR group, it would change what the operator
/// joins, so the search is refused with core's sentence as before, at
/// every scope.
#[test]
fn a_tag_beside_an_operator_is_still_refused() {
    let (_tmp, session) = refusal_vault();
    for scope in every_search_scope() {
        for query in [
            "alpha OR #project",
            "#project AND alpha",
            "NOT #project",
            "alpha NOT #project",
            "(#project OR alpha)",
            "NEAR(#project alpha)",
            "NEAR(alpha #project, 1)",
            "(NEAR(alpha #project, 1))",
        ] {
            assert_eq!(
                refusal_message(&session, query, &scope),
                REFUSED,
                "{query:?} at {scope:?}"
            );
        }
    }
}

/// FTS5's implicit AND binds tighter than OR and NOT: `alpha OR beta
/// #project` is `alpha OR (beta AND #project)`. Lifting the tag out to
/// join the whole search would change what it finds, so a tag in a query
/// with an OR outside every group, or after a NOT outside every group, is
/// refused with core's sentence as before, at every scope.
#[test]
fn a_tag_in_a_query_with_or_or_after_not_is_still_refused() {
    let (_tmp, session) = refusal_vault();
    for scope in every_search_scope() {
        for query in [
            "alpha OR beta #project",
            "#project alpha OR beta",
            "alpha NOT beta #project",
            "alpha OR(beta) #project",
            "(alpha)OR(beta) #project",
        ] {
            assert_eq!(
                refusal_message(&session, query, &scope),
                REFUSED,
                "{query:?} at {scope:?}"
            );
        }
    }
}

/// Punctuation and brackets around a tag are not part of it, as a note's
/// own `#project,` carries the tag `project`: `#project,` and
/// `(#project).` find the tagged note.
#[test]
fn a_tag_with_punctuation_around_it_finds_the_tagged_note() {
    let (_tmp, session) = vault_of(&[
        ("notes/tagged.md", "a plan #project, due soon"),
        ("notes/untagged.md", "the project without its tag"),
    ]);
    for query in ["#project,", "(#project)", "(#project),", "((#project).)"] {
        assert_eq!(
            found_in_vault(&session, query),
            vec!["notes/tagged.md"],
            "{query}"
        );
    }
}

/// AND, OR or NOT inside a tag or a longer word is part of that word, so
/// brackets elsewhere in the search make no group of it.
#[test]
fn an_operators_name_inside_a_word_is_part_of_the_word() {
    let (_tmp, session) = vault_of(&[
        ("notes/legal.md", "sign and/or initial (legal)"),
        ("notes/music.md", "rock-and-roll (live)"),
        ("notes/nested.md", "notes for a draft #project/not"),
        ("notes/tagged.md", "a draft #or"),
        ("notes/words.md", "a draft or a project, not legal, live"),
    ]);
    for (query, found) in [
        ("AND/OR (legal)", "notes/legal.md"),
        ("ROCK-AND-ROLL (LIVE)", "notes/music.md"),
        ("#project/NOT notes (draft)", "notes/nested.md"),
        ("#OR (draft)", "notes/tagged.md"),
        ("**NOT** legal, live", "notes/words.md"),
        ("{not} legal, live", "notes/words.md"),
    ] {
        assert_eq!(found_in_vault(&session, query), vec![found], "{query}");
    }
}

/// A query holds at most 32 tags, each a predicate of its own: 32 find
/// the note that carries them all, and 33 are refused with core's
/// sentence, at every scope.
#[test]
fn thirty_two_tags_run_and_thirty_three_are_refused() {
    let tags = |count: usize| {
        (1..=count)
            .map(|n| format!("#tag{n}"))
            .collect::<Vec<_>>()
            .join(" ")
    };
    let all = tags(33);
    let some = tags(31);
    let (_tmp, session) = vault_of(&[
        ("notes/all.md", all.as_str()),
        ("notes/some.md", some.as_str()),
    ]);
    assert_eq!(found_in_vault(&session, &tags(32)), vec!["notes/all.md"]);
    for scope in every_search_scope() {
        assert_eq!(
            refusal_message(&session, &tags(33), &scope),
            REFUSED,
            "{scope:?}"
        );
    }
}

/// Brackets around plain words are plain text: `budget (draft)` and
/// `Smith (2020)` each find the note holding both words, and not a note
/// holding only one of them.
#[test]
fn words_in_brackets_find_the_note_holding_them() {
    let (_tmp, session) = vault_of(&[
        ("notes/budget.md", "budget (draft) for March"),
        ("notes/budget_final.md", "budget final"),
        ("notes/smith.md", "Smith (2020) on tides"),
        ("notes/smith_later.md", "Smith 2021 on tides"),
    ]);
    assert_eq!(
        found_in_vault(&session, "budget (draft)"),
        vec!["notes/budget.md"]
    );
    assert_eq!(
        found_in_vault(&session, "Smith (2020)"),
        vec!["notes/smith.md"]
    );
}

/// A tag beside words in brackets joins them with AND: `#project notes
/// (draft)` finds the tagged note holding both words.
#[test]
fn a_tag_beside_words_in_brackets_finds_the_tagged_note_holding_them() {
    let (_tmp, session) = vault_of(&[
        ("notes/both.md", "#project notes (draft)"),
        ("notes/one_word.md", "#project notes final"),
        ("notes/untagged.md", "notes (draft) with no tag"),
    ]);
    assert_eq!(
        found_in_vault(&session, "#project notes (draft)"),
        vec!["notes/both.md"]
    );
}

/// One note for each of the owner's plain-text examples (2026-12-24), each
/// holding only its text, and a note that holds none of them.
const PLAIN_TEXT: &[(&str, &str)] = &[
    ("notes/contraction.md", "don't"),
    ("notes/dotted.md", "node.js"),
    ("notes/decimal.md", "1.5"),
    ("notes/language.md", "C++"),
    ("notes/email.md", "email@example.com"),
    ("notes/hyphen.md", "well-known"),
    ("notes/date.md", "2024-01-01"),
    ("notes/link.md", "https://example.com"),
    ("notes/label.md", "TODO:"),
    ("notes/wikilink.md", "[[alpha]]"),
    ("notes/path.md", "a/b"),
    ("notes/percent.md", "50%"),
    ("notes/other.md", "nothing alike here"),
];

/// Every symbol in ordinary text is plain text: searching `text` finds the
/// one note that holds it.
fn plain_text_finds_its_note(text: &str) {
    let (_tmp, session) = vault_of(PLAIN_TEXT);
    let (path, _) = PLAIN_TEXT
        .iter()
        .find(|(_, held)| *held == text)
        .expect("a plain-text example");
    assert_eq!(found_in_vault(&session, text), vec![*path], "{text:?}");
}

#[test]
fn searching_a_contraction_finds_the_note_holding_it() {
    plain_text_finds_its_note("don't");
}

#[test]
fn searching_a_dotted_name_finds_the_note_holding_it() {
    plain_text_finds_its_note("node.js");
}

#[test]
fn searching_a_decimal_finds_the_note_holding_it() {
    plain_text_finds_its_note("1.5");
}

#[test]
fn searching_c_plus_plus_finds_the_note_holding_it() {
    plain_text_finds_its_note("C++");
}

#[test]
fn searching_an_email_address_finds_the_note_holding_it() {
    plain_text_finds_its_note("email@example.com");
}

#[test]
fn searching_a_hyphenated_word_finds_the_note_holding_it() {
    plain_text_finds_its_note("well-known");
}

#[test]
fn searching_a_date_finds_the_note_holding_it() {
    plain_text_finds_its_note("2024-01-01");
}

#[test]
fn searching_a_link_finds_the_note_holding_it() {
    plain_text_finds_its_note("https://example.com");
}

#[test]
fn searching_a_label_with_a_colon_finds_the_note_holding_it() {
    plain_text_finds_its_note("TODO:");
}

#[test]
fn searching_a_wikilink_finds_the_note_holding_it() {
    plain_text_finds_its_note("[[alpha]]");
}

#[test]
fn searching_a_slashed_pair_finds_the_note_holding_it() {
    plain_text_finds_its_note("a/b");
}

#[test]
fn searching_a_percentage_finds_the_note_holding_it() {
    plain_text_finds_its_note("50%");
}

/// Plain text runs at the Folder and Tag scopes as it does over the vault.
#[test]
fn plain_text_runs_at_every_scope() {
    let (_tmp, session) = vault_of(&[
        ("notes/a.md", "a well-known alpha #project"),
        ("notes/b.md", "nothing alike here"),
    ]);
    for scope in every_search_scope() {
        assert_eq!(
            found(&session, "well-known", &scope),
            vec!["notes/a.md"],
            "{scope:?}"
        );
    }
}

/// Every text with one symbol in it that step 0 saw FTS5 refuse, and the
/// rest of #2026's list, runs at every scope: none is refused.
#[test]
fn ordinary_text_with_a_symbol_runs_at_every_scope() {
    let (_tmp, session) = refusal_vault();
    for query in [
        "#project",
        "#project/sub",
        "don't",
        "it's",
        "e.g.",
        "node.js",
        "1.5",
        "C++",
        "email@example.com",
        "@name",
        "what?",
        "wow!",
        "foo, bar",
        "[[alpha]]",
        "- [ ] task",
        "**bold**",
        "`code`",
        "> quote",
        "a/b",
        "~/notes",
        "$100",
        "50%",
        "well-known",
        "self-care",
        "2024-01-01",
        "https://example.com",
        "TODO:",
        "foo:bar",
        "title:foo",
        "-x",
        "(foo",
        "foo)",
        "budget (draft",
        "1) alpha",
        "f(x) :)",
    ] {
        for scope in every_search_scope() {
            if let Err(error) = session.full_text_search(query, &scope, &CancelToken::new()) {
                panic!("{query:?} at {scope:?}: refused with {error:?}");
            }
        }
    }
}

/// A search of symbols with no word in them is plain text the index holds
/// no word of: it finds nothing, at every scope (the Tag scope included:
/// it is not the scope's empty search), and is not refused. Brackets
/// around nothing, or around a symbol, are plain text too.
#[test]
fn a_search_of_symbols_alone_finds_nothing() {
    let (_tmp, session) = refusal_vault();
    for query in ["*", "^", "+", "?", "#", "-", "%", "()", "(?)"] {
        for scope in every_search_scope() {
            let result = session
                .full_text_search(query, &scope, &CancelToken::new())
                .unwrap_or_else(|error| panic!("{query:?} at {scope:?}: {error:?}"));
            assert!(result.rows.is_empty(), "{query:?} at {scope:?}");
            assert_eq!(result.summary, "Search returned no results.");
        }
    }
}

/// A vault for the operators beside plain text: the words, their order,
/// and two notes whose words stand near and far apart.
fn operator_vault() -> (tempfile::TempDir, VaultSession) {
    vault_of(&[
        ("notes/both.md", "well-known node.js"),
        ("notes/first.md", "well-known alone"),
        ("notes/second.md", "node.js alone"),
        ("notes/reversed.md", "known well node.js"),
        ("notes/near.md", "don't 1.5"),
        ("notes/far.md", "don't wait for it 1.5"),
    ])
}

#[test]
fn and_keeps_its_meaning_beside_plain_text() {
    let (_tmp, session) = operator_vault();
    assert_eq!(
        found_in_vault(&session, "well-known AND node.js"),
        vec!["notes/both.md"]
    );
}

#[test]
fn or_keeps_its_meaning_beside_plain_text() {
    let (_tmp, session) = operator_vault();
    assert_eq!(
        found_in_vault(&session, "well-known OR node.js"),
        vec![
            "notes/both.md",
            "notes/first.md",
            "notes/reversed.md",
            "notes/second.md"
        ]
    );
}

#[test]
fn not_keeps_its_meaning_beside_plain_text() {
    let (_tmp, session) = operator_vault();
    assert_eq!(
        found_in_vault(&session, "well-known NOT node.js"),
        vec!["notes/first.md"]
    );
}

/// NEAR, brackets beside AND, OR or NOT, and one of the three right
/// before a `^` or a `{`, are FTS5's own search language. A search that holds one and a symbol FTS5 refuses keeps
/// core's sentence at every scope, so it never finds something else than
/// it says; the word with the symbol in double quotes, it runs.
#[test]
fn a_group_beside_a_symbol_is_still_refused() {
    let (_tmp, session) = operator_vault();
    let refusals = refusal_vault();
    let run = "OR(".repeat(20_000);
    for scope in every_search_scope() {
        for query in [
            "(well-known OR alone) AND node.js",
            "alone OR (well-known node.js)",
            "alone OR(well-known)",
            "f(x) OR node.js",
            "alpha OR beta-gamma)",
            "NEAR(don't 1.5, 1)",
            "NEAR (don't 1.5)",
            "(NEAR(don't 1.5))",
            "(NEAR (don't 1.5))",
            // FTS5 ends a word at any symbol, not only at a bracket.
            "(alpha OR^beta.)",
            "body_text:NEAR(alpha. beta)",
            "alpha NOT^beta #project",
            "alpha OR^beta. gamma",
            "alpha NOT{body_text}:beta.",
            &run,
        ] {
            assert_eq!(
                refusal_message(&refusals.1, query, &scope),
                REFUSED,
                "{:?} at {scope:?}",
                &query[..query.len().min(40)]
            );
        }
    }
    assert_eq!(
        found_in_vault(&session, "(\"well-known\" OR alone) AND \"node.js\""),
        vec!["notes/both.md", "notes/second.md"]
    );
    assert_eq!(
        found_in_vault(&session, "NEAR(\"don't\" \"1.5\", 1)"),
        vec!["notes/near.md"]
    );
}

/// Every search of up to five words, stars, operators, brackets and NEAR
/// distances that FTS5 reads, with and without a space between any two,
/// finds the same notes when a full stop after each word sends it to the
/// second reading, or is refused: a NEAR group, and brackets beside an
/// operator. None finds anything else.
#[test]
fn the_second_reading_finds_what_fts5_finds_for_every_short_search() {
    let (_tmp, session) = vault_of(&[
        ("notes/alpha.md", "alpha"),
        ("notes/beta.md", "beta"),
        ("notes/longer.md", "alphabet betas"),
        ("notes/apart.md", "alpha one two three four beta"),
        ("notes/close.md", "beta alpha"),
        ("notes/neither.md", "gamma"),
    ]);
    const TOKENS: [&str; 10] = [
        "alpha", "beta", "(", ")", "AND", "OR", "NOT", "NEAR(", ",1", "*",
    ];
    const LONGEST: u32 = 5;
    let paths = |query: &str| {
        session
            .full_text_search(query, &crate::SearchScope::Vault, &CancelToken::new())
            .map(|found| {
                let mut paths: Vec<_> = found.rows.into_iter().map(|row| row.path).collect();
                paths.sort();
                paths
            })
    };
    let mut compared = 0;
    let mut differ = Vec::new();
    for length in 1..=LONGEST {
        for number in 0..TOKENS.len().pow(length) {
            let tokens: Vec<&str> = (0..length)
                .map(|place| TOKENS[number / TOKENS.len().pow(place) % TOKENS.len()])
                .collect();
            // Spaces never change what FTS5 refuses here, so one try
            // answers for every spacing.
            if fts5_refuses(&session, &tokens.join(" ")) {
                continue;
            }
            // Bit n puts a space after token n.
            for spaces in 0..1_u32 << (length - 1) {
                let spaced = |place: usize| spaces >> place & 1 == 1;
                // A star against the text after it is plain text, below.
                let words_meet = tokens.windows(2).enumerate().any(|(place, pair)| {
                    !spaced(place)
                        && pair[0].ends_with(|c: char| c.is_alphanumeric() || c == '*')
                        && pair[1].starts_with(char::is_alphanumeric)
                });
                if words_meet {
                    continue;
                }
                let written = |stop: &str| {
                    let mut query = String::new();
                    for (place, token) in tokens.iter().enumerate() {
                        query.push_str(token);
                        if matches!(*token, "alpha" | "beta") {
                            query.push_str(stop);
                        }
                        if place + 1 < tokens.len() && spaced(place) {
                            query.push(' ');
                        }
                    }
                    query
                };
                let (query, dotted) = (written(""), written("."));
                let expected = paths(&query).unwrap();
                let found = paths(&dotted);
                let holds = |held: &[&str]| tokens.iter().any(|token| held.contains(token));
                if holds(&["NEAR("]) || (holds(&["(", ")"]) && holds(&["AND", "OR", "NOT"])) {
                    if !matches!(found, Err(VaultError::InvalidQuery { .. })) {
                        differ.push(format!("{dotted:?} is not refused: {found:?}"));
                    }
                    continue;
                }
                if !matches!(&found, Ok(found) if *found == expected) {
                    differ.push(format!("{query:?}: {expected:?}; {dotted:?}: {found:?}"));
                }
                compared += 1;
            }
        }
    }
    assert!(
        differ.is_empty(),
        "{} of {compared} differ:\n{}",
        differ.len(),
        differ[..differ.len().min(20)].join("\n")
    );
    assert!(
        compared > 500,
        "premise: FTS5 reads many of them: {compared}"
    );
}

/// Brackets around plain words are plain text, so a search with them finds
/// what it finds without them: the operand's star keeps its meaning past
/// any closing brackets and spaces, for a word and for a quoted phrase, as
/// FTS5 reads a star. A star after an opening bracket, or after a symbol
/// of its own, is plain text with nothing to search.
#[test]
fn a_star_past_closing_brackets_is_the_operands_own() {
    let (_tmp, session) = vault_of(&[
        ("notes/whole.md", "well kno"),
        ("notes/longer.md", "well-known"),
        ("notes/both.md", "well-known node"),
    ]);
    for operand in ["well-kno", "\"well-kno\""] {
        let exact = found_in_vault(&session, "\"well kno\"");
        let starred = found_in_vault(&session, "\"well kno\"*");
        assert_eq!(exact, vec!["notes/whole.md"]);
        assert_eq!(starred.len(), 3, "premise: the star finds longer words");
        for depth in 0..4 {
            let (open, close) = ("(".repeat(depth), ")".repeat(depth));
            for inside in 0..=depth {
                let (first, last) = close.split_at(inside);
                for star in ["*", " *", " * "] {
                    let query = format!("{open}{operand}{first}{star}{last}");
                    assert_eq!(found_in_vault(&session, &query), starred, "{query:?}");
                }
            }
            for query in [
                format!("{open}{operand}{close}"),
                format!("{open}{operand}{close} + *"),
                format!("{open}{operand}(*){close}"),
            ] {
                assert_eq!(found_in_vault(&session, &query), exact, "{query:?}");
            }
        }
        assert_eq!(
            found_in_vault(&session, &format!("({operand})* (node)")),
            found_in_vault(&session, "\"well kno\"* node"),
            "{operand:?}"
        );
    }
}

/// A star against the text after it is plain text, as Markdown writes it:
/// neither a prefix nor the start of an operator.
#[test]
fn a_star_against_the_text_after_it_is_plain_text() {
    let (_tmp, session) = vault_of(&[
        ("notes/emphasis.md", "it's *NOT done* yet"),
        ("notes/product.md", "2*3 isn't 2+3"),
        ("notes/other.md", "it's done, as notes go: 23"),
    ]);
    for (query, note) in [
        ("it's *NOT done*", "notes/emphasis.md"),
        ("it's **NOT done**", "notes/emphasis.md"),
        ("isn't 2*3", "notes/product.md"),
    ] {
        assert_eq!(found_in_vault(&session, query), vec![note], "{query:?}");
    }
}

/// A long run of brackets is answered, whatever it nests.
#[test]
fn a_long_run_of_brackets_is_answered() {
    let (_tmp, session) = refusal_vault();
    let deep = format!("{}alpha{}", "(".repeat(20_000), ")".repeat(20_000));
    assert_eq!(found_in_vault(&session, &deep), vec!["notes/a.md"]);
    let nested = format!("{}alpha{}", "NEAR()(".repeat(20_000), ")".repeat(20_000));
    let groups = format!("{}alpha.", "NEAR(a)b ".repeat(20_000));
    for query in [&nested, &groups] {
        let answer =
            session.full_text_search(query, &crate::SearchScope::Vault, &CancelToken::new());
        assert!(
            matches!(answer, Ok(_) | Err(VaultError::InvalidQuery { .. })),
            "{answer:?}"
        );
    }
}

/// Whether FTS5 itself refuses `query`.
fn fts5_refuses(session: &VaultSession, query: &str) -> bool {
    let conn = session.conn.lock().unwrap();
    conn.query_row(
        "SELECT count(*) FROM files_fts WHERE files_fts MATCH ?1",
        [query],
        |row| row.get::<_, i64>(0),
    )
    .is_err()
}

#[test]
fn a_quoted_phrase_keeps_its_meaning_beside_plain_text() {
    let (_tmp, session) = operator_vault();
    assert_eq!(
        found_in_vault(&session, "\"well known\" node.js"),
        vec!["notes/both.md"]
    );
}

#[test]
fn a_trailing_star_keeps_its_meaning_beside_plain_text() {
    let (_tmp, session) = operator_vault();
    assert_eq!(
        found_in_vault(&session, "well-kno*"),
        vec!["notes/both.md", "notes/first.md"]
    );
    // After the brackets around plain words, or inside them, too.
    for query in ["(well-kno)*", "((well-kno)*)", "(well-kno*)", "well(kno)*"] {
        assert_eq!(
            found_in_vault(&session, query),
            vec!["notes/both.md", "notes/first.md"],
            "{query:?}"
        );
    }
    assert_eq!(found_in_vault(&session, "(well-kno)"), Vec::<String>::new());
}

#[test]
fn slow_path_insert_populates_fts() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/alpha.md", b"hello world uniquetokenalpha")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    assert_eq!(fts_match_count(&session, "uniquetokenalpha"), 1);
    assert_eq!(fts_match_count(&session, "hello"), 1);
    assert_eq!(fts_match_count(&session, "totallyabsenttokenxyz"), 0);
}

#[test]
fn slow_path_update_replaces_fts_tokens() {
    let (tmp, session) = make_vault(|p| {
        p.write_file("notes/n.md", b"oldmarkertext").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    assert_eq!(fts_match_count(&session, "oldmarkertext"), 1);

    // A DIFFERENT-length rewrite: the scanner's fast path compares
    // (mtime, size, ctime), Windows reports no portable ctime, and a
    // same-length rewrite landing in the same coarse-mtime granule
    // matched the tuple and skipped the re-read — a rare CI-only
    // flake in this test (observed 2026-08-02; the W4-3 rounds 13-15
    // coarse-mtime analysis explains it). Changing the size keeps
    // the test about FTS replacement, not stat granularity.
    let provider = FsVaultProvider::new(tmp.path().to_path_buf());
    provider
        .write_file("notes/n.md", b"newmarkertext now longer")
        .unwrap();
    session.scan_initial(&CancelToken::new()).unwrap();

    assert_eq!(
        fts_match_count(&session, "oldmarkertext"),
        0,
        "stale token survived a content change"
    );
    assert_eq!(fts_match_count(&session, "newmarkertext"), 1);
}

#[test]
fn delete_from_files_removes_fts_row() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/drop.md", b"droppablecontenttoken")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    assert_eq!(fts_match_count(&session, "droppablecontenttoken"), 1);

    // Simulate the future stale-row sweep by deleting directly.
    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "DELETE FROM files WHERE path = ?1",
            rusqlite::params!["notes/drop.md"],
        )
        .unwrap();
    }
    assert_eq!(fts_match_count(&session, "droppablecontenttoken"), 0);
}

#[test]
fn fast_path_does_not_touch_fts_index() {
    // Drives the AFTER UPDATE OF body_text trigger discipline:
    // a rescan with no on-disk changes must skip the body decode
    // AND the FTS rewrite. The check is functional rather than
    // structural — we assert the token is searchable before AND
    // after, and that no duplicate result rows show up (an
    // over-eager trigger would re-insert the same body and
    // produce two MATCHing rows for one file).
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/stable.md", b"stablecontentmarker")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let before = fts_match_count(&session, "stablecontentmarker");
    assert_eq!(before, 1);

    session.scan_initial(&CancelToken::new()).unwrap();
    let after = fts_match_count(&session, "stablecontentmarker");
    assert_eq!(after, 1, "fast path duplicated the FTS row");
    assert_eq!(after, before);
}

#[test]
fn non_markdown_files_have_empty_fts_body() {
    // We deliberately skip body decode for non-markdown files —
    // they shouldn't appear in keyword searches over text.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/note.md", b"searchableprose").unwrap();
        p.write_file("notes/img.png", b"binarynotsearchable")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    assert_eq!(fts_match_count(&session, "searchableprose"), 1);
    assert_eq!(fts_match_count(&session, "binarynotsearchable"), 0);
}

#[test]
fn fts_indexes_only_markdown_bodies() {
    // Codoki PR-84 invariant rendered functionally: distinct
    // tokens in markdown files match, distinct tokens in
    // non-markdown files do not. (We can't use
    // `COUNT(*) FROM files_fts` because external-content FTS5
    // returns content-table rows from a bare SELECT, not the
    // indexed-row count.)
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/a.md", b"alphacontent").unwrap();
        p.write_file("notes/b.md", b"betacontent").unwrap();
        p.write_file("notes/c.png", b"binarygammacontent").unwrap();
        p.write_file("notes/d.txt", b"plaindeltacontent").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    assert_eq!(fts_match_count(&session, "alphacontent"), 1);
    assert_eq!(fts_match_count(&session, "betacontent"), 1);
    assert_eq!(fts_match_count(&session, "binarygammacontent"), 0);
    assert_eq!(fts_match_count(&session, "plaindeltacontent"), 0);
}

#[test]
fn flipping_is_markdown_to_zero_removes_fts_row() {
    // Exercises the AFTER UPDATE OF body_text trigger's
    // is_markdown-gated branches. Simulates an external rename
    // where notes/swap.md becomes a non-markdown file under the
    // same path: is_markdown flips 1 → 0, body_text empties,
    // and the FTS row must come out.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/swap.md", b"transitiontoken").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    assert_eq!(fts_match_count(&session, "transitiontoken"), 1);

    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "UPDATE files SET is_markdown = 0, body_text = '' WHERE path = ?1",
            rusqlite::params!["notes/swap.md"],
        )
        .unwrap();
    }
    assert_eq!(
        fts_match_count(&session, "transitiontoken"),
        0,
        "FTS row should be removed when is_markdown flips to 0"
    );
}

#[test]
fn full_text_search_finds_plain_term() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/alpha.md", b"hello uniquetokenalpha world")
            .unwrap();
        p.write_file("notes/beta.md", b"unrelated content").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let result = session
        .full_text_search(
            "uniquetokenalpha",
            &crate::SearchScope::Vault,
            &CancelToken::new(),
        )
        .unwrap();
    assert_eq!(result.rows.len(), 1);
    assert_eq!(result.rows[0].path, "notes/alpha.md");
    assert!(result.rows[0].snippet.contains("uniquetokenalpha"));
    assert!(result.rows[0].snippet.contains(crate::SNIPPET_HIT_START));
    assert_eq!(result.summary, "Search returned 1 result.");
}

#[test]
fn full_text_search_finds_phrase_match() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file(
            "notes/phrase.md",
            b"foreground task: write integration tests today",
        )
        .unwrap();
        p.write_file("notes/wrong-order.md", b"tests write today integration")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    // FTS5 phrase queries use double quotes.
    let result = session
        .full_text_search(
            "\"write integration tests\"",
            &crate::SearchScope::Vault,
            &CancelToken::new(),
        )
        .unwrap();
    assert_eq!(result.rows.len(), 1);
    assert_eq!(result.rows[0].path, "notes/phrase.md");
}

#[test]
fn full_text_search_scope_folder_filters_results() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/inside.md", b"sharedtoken in notes")
            .unwrap();
        p.write_file("archive/outside.md", b"sharedtoken in archive")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let vault_all = session
        .full_text_search(
            "sharedtoken",
            &crate::SearchScope::Vault,
            &CancelToken::new(),
        )
        .unwrap();
    assert_eq!(vault_all.rows.len(), 2);

    let notes_only = session
        .full_text_search(
            "sharedtoken",
            &crate::SearchScope::Folder("notes".to_string()),
            &CancelToken::new(),
        )
        .unwrap();
    assert_eq!(notes_only.rows.len(), 1);
    assert_eq!(notes_only.rows[0].path, "notes/inside.md");

    let archive_only = session
        .full_text_search(
            "sharedtoken",
            &crate::SearchScope::Folder("archive".to_string()),
            &CancelToken::new(),
        )
        .unwrap();
    assert_eq!(archive_only.rows.len(), 1);
    assert_eq!(archive_only.rows[0].path, "archive/outside.md");
}

#[test]
fn full_text_search_folder_scope_escapes_like_meta_chars() {
    // Codoki PR-85 callout: a folder name with `_` must compare
    // literally, not as a LIKE wildcard. `sales_q1` and
    // `salesXq1` overlap under un-escaped LIKE matching; the
    // escape must keep them distinct.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("sales_q1/note.md", b"underscoretoken")
            .unwrap();
        p.write_file("salesXq1/note.md", b"underscoretoken")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let result = session
        .full_text_search(
            "underscoretoken",
            &crate::SearchScope::Folder("sales_q1".to_string()),
            &CancelToken::new(),
        )
        .unwrap();
    let paths: Vec<&str> = result.rows.iter().map(|r| r.path.as_str()).collect();
    assert_eq!(paths, vec!["sales_q1/note.md"]);
}

#[test]
fn full_text_search_pre_cancelled_returns_immediately() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/anything.md", b"contenttoken").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let cancel = CancelToken::new();
    cancel.cancel();
    match session.full_text_search("contenttoken", &crate::SearchScope::Vault, &cancel) {
        Err(VaultError::Cancelled) => {}
        other => panic!("expected Cancelled, got {other:?}"),
    }
}

#[test]
fn full_text_search_reserved_scopes_return_unsupported() {
    // #93 item 2: File used to return `Cancelled` as a placeholder,
    // confusing retry-on-cancel callers. It now returns
    // `Unsupported`. Tag is no longer reserved (#508) — it has its
    // own live tests below.
    let (_tmp, session) = make_vault(|_| {});
    let cancel = CancelToken::new();
    match session.full_text_search(
        "anything",
        &crate::SearchScope::File("notes/x.md".to_string()),
        &cancel,
    ) {
        Err(VaultError::Unsupported { feature }) => {
            assert!(
                feature.contains("File"),
                "expected feature label to identify File, got {feature:?}"
            );
        }
        other => panic!("expected Unsupported for File scope, got {other:?}"),
    }
}

// --- SearchScope::Tag (#508) ---

fn tag_scope(tag: &str) -> crate::SearchScope {
    crate::SearchScope::Tag(tag.to_string())
}

#[test]
fn tag_scope_empty_query_lists_all_tagged_files_frontmatter_and_inline() {
    let (_tmp, session) = make_vault(|p| {
        // Frontmatter tag only.
        p.write_file("notes/fm.md", b"---\ntags: [project]\n---\nbody\n")
            .unwrap();
        // Inline tag only.
        p.write_file("notes/inline.md", b"see #project here\n")
            .unwrap();
        // Neither — must be excluded.
        p.write_file("notes/none.md", b"nothing tagged\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let result = session
        .full_text_search("", &tag_scope("project"), &CancelToken::new())
        .unwrap();
    let paths: Vec<&str> = result.rows.iter().map(|r| r.path.as_str()).collect();
    // Path order, both dimensions, none excluded.
    assert_eq!(paths, vec!["notes/fm.md", "notes/inline.md"]);
    // Empty-query tag rows carry no snippet and score 0.
    for row in &result.rows {
        assert_eq!(row.snippet, "");
        assert_eq!(row.score, 0.0);
    }
    assert_eq!(result.summary, "Search returned 2 results.");
}

#[test]
fn tag_scope_nonempty_query_intersects_fts_with_tag() {
    let (_tmp, session) = make_vault(|p| {
        // Has the tag AND the word.
        p.write_file("notes/both.md", b"#project sharedword here\n")
            .unwrap();
        // Has the tag but NOT the word.
        p.write_file("notes/tag_only.md", b"#project unrelated text\n")
            .unwrap();
        // Has the word but NOT the tag.
        p.write_file("notes/word_only.md", b"sharedword no tag\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let result = session
        .full_text_search("sharedword", &tag_scope("project"), &CancelToken::new())
        .unwrap();
    let paths: Vec<&str> = result.rows.iter().map(|r| r.path.as_str()).collect();
    assert_eq!(paths, vec!["notes/both.md"]);
    assert!(result.rows[0].snippet.contains("sharedword"));
}

#[test]
fn tag_scope_suppresses_tags_in_code_and_comments() {
    // The inline dimension reuses highlight_spans, so a `#tag` inside
    // a code fence / inline code / comment is NOT indexed.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/fenced.md", b"```\n#project inside code\n```\n")
            .unwrap();
        p.write_file("notes/comment.md", b"%% #project in a comment %%\n")
            .unwrap();
        p.write_file("notes/inlinecode.md", b"`#project` in code span\n")
            .unwrap();
        p.write_file("notes/real.md", b"a genuine #project tag\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let result = session
        .full_text_search("", &tag_scope("project"), &CancelToken::new())
        .unwrap();
    let paths: Vec<&str> = result.rows.iter().map(|r| r.path.as_str()).collect();
    assert_eq!(paths, vec!["notes/real.md"]);
}

#[test]
fn tag_scope_nested_child_matches_parent_but_not_sibling() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/nested.md", b"work #area/subarea done\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    // Parent scope matches the nested child.
    let parent = session
        .full_text_search("", &tag_scope("area"), &CancelToken::new())
        .unwrap();
    assert_eq!(
        parent
            .rows
            .iter()
            .map(|r| r.path.as_str())
            .collect::<Vec<_>>(),
        vec!["notes/nested.md"]
    );
    // Exact scope of the full nested tag also matches.
    let exact = session
        .full_text_search("", &tag_scope("area/subarea"), &CancelToken::new())
        .unwrap();
    assert_eq!(exact.rows.len(), 1);
    // A sibling / unrelated leaf does NOT match.
    let sibling = session
        .full_text_search("", &tag_scope("subarea"), &CancelToken::new())
        .unwrap();
    assert!(sibling.rows.is_empty());
}

#[test]
fn tag_scope_is_case_insensitive() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/cap.md", b"a #Project here\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let result = session
        .full_text_search("", &tag_scope("project"), &CancelToken::new())
        .unwrap();
    assert_eq!(result.rows.len(), 1);
    assert_eq!(result.rows[0].path, "notes/cap.md");
}

#[test]
fn tag_scope_like_metachars_do_not_over_match() {
    // A tag containing `_` must compare literally in the prefix arm,
    // not as a LIKE wildcard: `a_b`'s nested-child pattern is
    // `a\_b/%`, so a file tagged `aXb` never matches scope `a_b`.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/underscore.md", b"tag #a_b/child here\n")
            .unwrap();
        p.write_file("notes/other.md", b"tag #aXb/child here\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let result = session
        .full_text_search("", &tag_scope("a_b"), &CancelToken::new())
        .unwrap();
    let paths: Vec<&str> = result.rows.iter().map(|r| r.path.as_str()).collect();
    assert_eq!(paths, vec!["notes/underscore.md"]);
}

#[test]
fn tag_scope_dedups_inline_and_frontmatter_into_one_row() {
    // A file tagged both inline and in frontmatter with the same tag
    // appears once (file_tags stores the distinct set per file).
    let (_tmp, session) = make_vault(|p| {
        p.write_file(
            "notes/dup.md",
            b"---\ntags: [project]\n---\nbody #project inline\n",
        )
        .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let result = session
        .full_text_search("", &tag_scope("project"), &CancelToken::new())
        .unwrap();
    assert_eq!(result.rows.len(), 1);
    assert_eq!(result.rows[0].path, "notes/dup.md");
}

#[test]
fn tag_scope_rows_clear_when_tag_removed() {
    // Update path: removing the tag from a file drops its file_tags
    // rows on the next slow-path scan.
    let (tmp, session) = make_vault(|p| {
        p.write_file("notes/n.md", b"has #project tag\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    assert_eq!(
        session
            .full_text_search("", &tag_scope("project"), &CancelToken::new())
            .unwrap()
            .rows
            .len(),
        1
    );

    let provider = FsVaultProvider::new(tmp.path().to_path_buf());
    // The new body has the ORIGINAL's byte length, so the re-scan's fast
    // path (mtime_ms and size unchanged → skip) would keep the stale
    // file_tags rows if the rewrite landed inside the first write's
    // file-time tick (Windows file times move with the ~16 ms system
    // tick; PR #1180's run 33805992482 hit it). Rewrite until the mtime
    // advances — the remedy the other slow-path tests use.
    let original = provider.stat("notes/n.md").unwrap().mtime_ms;
    rewrite_until_mtime_advances(&provider, "notes/n.md", b"no more tag here\n", original);
    session.scan_initial(&CancelToken::new()).unwrap();
    assert!(
        session
            .full_text_search("", &tag_scope("project"), &CancelToken::new())
            .unwrap()
            .rows
            .is_empty(),
        "file_tags row survived tag removal"
    );
}

#[test]
fn tag_scope_empty_normalized_tag_returns_no_results() {
    // A scope tag that normalizes to empty (`#` alone) can't match.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/n.md", b"#project here\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let result = session
        .full_text_search("", &tag_scope("#"), &CancelToken::new())
        .unwrap();
    assert!(result.rows.is_empty());
    assert_eq!(result.summary, "Search returned no results.");
}

#[test]
fn full_text_search_returns_the_matching_file_with_snippet() {
    // Previous shape asserted on `line_number`, but #92 item 1
    // moved line derivation out of full_text_search (it pulled
    // body_text per hit just to compute the line). The
    // user-visible contract for this test is still meaningful:
    // a vault containing one note with a rare token, queried
    // for that token, returns exactly that one hit with a
    // non-empty snippet.
    let (_tmp, session) = make_vault(|p| {
        let body = b"line one\nline two\nline three has thetargettoken in it\nline four";
        p.write_file("notes/multi.md", body).unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let result = session
        .full_text_search(
            "thetargettoken",
            &crate::SearchScope::Vault,
            &CancelToken::new(),
        )
        .unwrap();
    assert_eq!(result.rows.len(), 1);
    assert_eq!(result.rows[0].path, "notes/multi.md");
    assert!(!result.rows[0].snippet.is_empty());
}

#[test]
fn full_text_search_empty_query_returns_empty_set() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/a.md", b"content").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let result = session
        .full_text_search("   ", &crate::SearchScope::Vault, &CancelToken::new())
        .unwrap();
    assert!(result.rows.is_empty());
    assert_eq!(result.summary, "Search returned no results.");
}

#[test]
fn flipping_is_markdown_to_one_adds_fts_row() {
    // Inverse transition: a previously non-markdown file (no
    // FTS row) becomes markdown with body content. The trigger
    // must insert.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/binary.png", b"originalbinaryjunk")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    // The non-markdown body never made it into FTS in the first
    // place — its tokens shouldn't match.
    assert_eq!(fts_match_count(&session, "originalbinaryjunk"), 0);

    {
        let conn = session.conn.lock().unwrap();
        conn.execute(
            "UPDATE files SET is_markdown = 1, body_text = 'newlysearchabletext' WHERE path = ?1",
            rusqlite::params!["notes/binary.png"],
        )
        .unwrap();
    }
    assert_eq!(fts_match_count(&session, "newlysearchabletext"), 1);
}
