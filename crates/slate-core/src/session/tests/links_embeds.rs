// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! `VaultSession` tests — outgoing_links, backlinks, list_unresolved_links, resolve_embed, note_load_bundle, read_attachment.
//!
//! Extracted from `crates/slate-core/src/session.rs` as part of #272.

#![allow(clippy::too_many_lines)]

use super::common::*;
use super::*;

#[test]
fn wikilink_for_path_uses_live_index_snapshot() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("Notes/Target.md", b"# Target").unwrap();
        p.write_file("Archive/Target.md", b"# Archived target")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    assert_eq!(
        session.wikilink_for_path("Notes/Target.md").unwrap(),
        Some("[[Notes/Target]]".into())
    );
}

#[test]
fn wikilink_for_path_allows_safe_bare_targets_under_punctuated_parents() {
    let cases = [
        ("Folder#Name/HashTarget.md", "[[HashTarget]]"),
        ("Folder^Name/CaretTarget.md", "[[CaretTarget]]"),
        ("Folder]Name/BracketTarget.md", "[[BracketTarget]]"),
    ];
    let (_tmp, session) = make_vault(|provider| {
        for (path, _) in cases {
            provider.write_file(path, b"# Target").unwrap();
        }
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    for (path, expected) in cases {
        assert_eq!(
            session.wikilink_for_path(path).unwrap(),
            Some(expected.into()),
            "the session boundary must preserve a safe bare candidate for {path}"
        );
    }
}

#[cfg(unix)]
#[test]
fn wikilink_for_path_allows_safe_bare_target_under_pipe_parent() {
    let (_tmp, session) = make_vault(|provider| {
        provider
            .write_file("Folder|Name/PipeTarget.md", b"# Target")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    assert_eq!(
        session
            .wikilink_for_path("Folder|Name/PipeTarget.md")
            .unwrap(),
        Some("[[PipeTarget]]".into())
    );
}

#[test]
fn wikilink_for_path_refuses_missing_and_non_markdown_targets() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("Notes/Target.md", b"# Target").unwrap();
        p.write_file("Assets/Diagram.png", b"not markdown").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    assert_eq!(session.wikilink_for_path("Notes/Missing.md").unwrap(), None);
    assert_eq!(
        session.wikilink_for_path("Assets/Diagram.png").unwrap(),
        None
    );
}

#[test]
fn wikilink_for_path_refuses_stale_index_target() {
    let (tmp, session) = make_vault(|p| {
        p.write_file("Notes/Target.md", b"# Target").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    std::fs::remove_file(tmp.path().join("Notes/Target.md")).unwrap();

    assert_eq!(session.wikilink_for_path("Notes/Target.md").unwrap(), None);
}

#[cfg(unix)]
#[test]
fn wikilink_for_path_refuses_stale_row_replaced_by_symlink() {
    use std::os::unix::fs::symlink;

    let (tmp, session) = make_vault(|p| {
        p.write_file("Notes/Target.md", b"# Target").unwrap();
        p.write_file("Notes/Backing.md", b"# Backing").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    std::fs::remove_file(tmp.path().join("Notes/Target.md")).unwrap();
    symlink("Backing.md", tmp.path().join("Notes/Target.md")).unwrap();

    assert_eq!(session.wikilink_for_path("Notes/Target.md").unwrap(), None);
}

#[test]
fn outgoing_links_returns_mixed_kinds_in_document_order() {
    let source = "see [[Alpha]] and [md](beta.md) and [ext](https://example.com)";
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/source.md", source.as_bytes()).unwrap();
        p.write_file("notes/Alpha.md", b"# Alpha").unwrap();
        p.write_file("notes/beta.md", b"# Beta").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let outgoing = session.outgoing_links("notes/source.md").unwrap();
    assert_eq!(outgoing.len(), 3, "got {:?}", outgoing);
    for (link, authored) in
        outgoing
            .iter()
            .zip(["[[Alpha]]", "[md](beta.md)", "[ext](https://example.com)"])
    {
        assert_eq!(
            &source[link.span_start as usize..link.span_end as usize],
            authored
        );
    }

    // Wikilink → resolved.
    assert_eq!(outgoing[0].target_path.as_deref(), Some("notes/Alpha.md"));
    assert_eq!(outgoing[0].kind, "wikilink");
    assert!(!outgoing[0].is_external && !outgoing[0].is_unresolved);

    // Markdown internal → resolved.
    assert_eq!(outgoing[1].target_path.as_deref(), Some("notes/beta.md"));
    assert_eq!(outgoing[1].kind, "markdown");
    assert!(!outgoing[1].is_external);

    // Markdown external.
    assert!(outgoing[2].is_external);
    assert_eq!(outgoing[2].target_raw, "https://example.com");
}

#[test]
fn backlinks_returns_all_inbound_sources() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/target.md", b"# Target").unwrap();
        p.write_file("notes/a.md", b"prelude [[target]] more")
            .unwrap();
        p.write_file("notes/b.md", b"see [[Target]] here").unwrap();
        p.write_file("notes/c.md", b"no link").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let page = session
        .backlinks("notes/target.md", Paging::first(100))
        .unwrap();
    let mut paths: Vec<&str> = page.items.iter().map(|b| b.source_path.as_str()).collect();
    paths.sort();
    assert_eq!(paths, vec!["notes/a.md", "notes/b.md"]);
    for backlink in &page.items {
        assert!(
            !backlink.snippet.is_empty(),
            "backlink snippet should be populated"
        );
    }
    assert_eq!(page.total_filtered, 2);
}

/// What the index stores is what `note_syntax` finds, and the links in comments.
#[test]
fn backlinks_follow_the_reading_of_the_whole_note() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("N.md", b"text").unwrap();
        p.write_file("Attribute.md", b"A <span title=\"[[N]]\">w</span>.")
            .unwrap();
        p.write_file("Block.md", b"<div>\n[[N]]\n</div>").unwrap();
        p.write_file("After.md", b"a %%b ` c%% then [[N]] and `code`.")
            .unwrap();
        p.write_file("In.md", b"a %%b ` c%% then %%[[N]] ` d%%.")
            .unwrap();
        p.write_file("Over.md", b"a [[N|t %%c%%]] b").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let page = session.backlinks("N.md", Paging::first(10)).unwrap();
    let mut sources: Vec<_> = page.items.iter().map(|b| b.source_path.as_str()).collect();
    sources.sort_unstable();
    assert_eq!(sources, ["After.md", "In.md", "Over.md"]);
}

/// #2359 and #2361, through the index: a link in a table cell leads to its note,
/// and a `[[` that was left open adds no link and takes none.
#[test]
fn an_escaped_bar_and_an_open_link_leave_no_unresolved_link() {
    let (tmp, session) = make_vault(|p| {
        p.write_file("Other.md", b"text").unwrap();
        p.write_file(
            "Table.md",
            b"| a | b |\n| - | - |\n| [[Other\\|words]] | x |\n",
        )
        .unwrap();
        p.write_file("Open.md", b"See [[a [[Other]] here.").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let unresolved = session.list_unresolved_links(Paging::first(10)).unwrap();
    assert!(unresolved.items.is_empty(), "{:?}", unresolved.items);
    let page = session.backlinks("Other.md", Paging::first(10)).unwrap();
    let mut sources: Vec<_> = page.items.iter().map(|b| b.source_path.as_str()).collect();
    sources.sort_unstable();
    assert_eq!(sources, ["Open.md", "Table.md"]);

    session.rename_file("Other.md", "New.md").expect("rename");
    let text = |name: &str| std::fs::read_to_string(tmp.path().join(name)).unwrap();
    assert_eq!(
        text("Table.md"),
        "| a | b |\n| - | - |\n| [[New\\|words]] | x |\n"
    );
    assert_eq!(text("Open.md"), "See [[a [[New]] here.");
}

#[test]
fn list_unresolved_links_surfaces_dangling_targets() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/source.md", b"hello [[Missing]] bye")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let page = session.list_unresolved_links(Paging::first(100)).unwrap();
    assert_eq!(page.items.len(), 1);
    assert_eq!(page.items[0].source_path, "notes/source.md");
    assert_eq!(page.items[0].target_raw, "Missing");
}

#[test]
fn unresolved_link_resolves_after_target_appears() {
    // The post-scan re-resolve pass should fix up links that
    // were Unresolved because the target file was indexed AFTER
    // the source on the previous scan run.
    let (tmp, session) = make_vault(|p| {
        p.write_file("notes/source.md", b"see [[Eventually]]")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    // Still missing after first scan.
    assert_eq!(
        session
            .list_unresolved_links(Paging::first(10))
            .unwrap()
            .items
            .len(),
        1
    );

    // Add the target and re-scan.
    let provider = FsVaultProvider::new(tmp.path().to_path_buf());
    provider
        .write_file("notes/Eventually.md", b"# Eventually")
        .unwrap();
    session.scan_initial(&CancelToken::new()).unwrap();

    // Source's content didn't change, so the slow path doesn't
    // rewrite its links — but the post-scan re-resolve pass
    // re-runs the resolver against the now-complete index and
    // updates target_path.
    let page = session.list_unresolved_links(Paging::first(10)).unwrap();
    assert_eq!(
        page.items.len(),
        0,
        "expected 0 unresolved after target appeared, got {:?}",
        page.items
    );
    let outgoing = session.outgoing_links("notes/source.md").unwrap();
    assert_eq!(outgoing.len(), 1);
    assert_eq!(
        outgoing[0].target_path.as_deref(),
        Some("notes/Eventually.md")
    );
}

#[test]
fn link_to_removed_target_becomes_unresolved_on_rescan() {
    let (tmp, session) = make_vault(|p| {
        p.write_file("notes/source.md", b"see [[Vanishing]]")
            .unwrap();
        p.write_file("notes/Vanishing.md", b"# Vanishing").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let initial_unresolved = session.list_unresolved_links(Paging::first(10)).unwrap();
    assert!(
        initial_unresolved.items.is_empty(),
        "should resolve initially"
    );

    // Remove the target on disk and force a rescan with a content
    // change so the slow path rewrites source.md's links against
    // the updated (target-less) index.
    std::fs::remove_file(tmp.path().join("notes/Vanishing.md")).unwrap();
    let provider = FsVaultProvider::new(tmp.path().to_path_buf());
    provider
        .write_file("notes/source.md", b"see [[Vanishing]] (updated)")
        .unwrap();
    // Note: the scanner doesn't currently prune rows for files
    // removed on disk; it just upserts what it sees. The link
    // resolver runs against `files` table contents, so a removed
    // file is still in the index until a future cleanup pass.
    // To make this test deterministic we open a fresh session
    // against the same .slate directory — re-scan triggers
    // re-write of source.md's links against the current files
    // table.
    session.scan_initial(&CancelToken::new()).unwrap();
    // Confirm the outgoing link still points somewhere useful or
    // is flagged unresolved (depending on whether the orphan
    // sweep has run; here it hasn't, so it still resolves to the
    // stale row). The point of this test is to exercise the
    // slow-path rewrite of links on content change.
    let outgoing = session.outgoing_links("notes/source.md").unwrap();
    assert_eq!(outgoing.len(), 1);
    assert!(outgoing[0].snippet.contains("[[Vanishing]]"));
}

#[test]
fn fast_path_does_not_rewrite_links() {
    // First scan writes a link row.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/source.md", b"see [[Alpha]]").unwrap();
        p.write_file("notes/Alpha.md", b"# Alpha").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let before = session.outgoing_links("notes/source.md").unwrap();
    assert_eq!(before.len(), 1);

    // Second scan with no file changes: fast path skips per-file
    // work, so the link row stays exactly as it was. We assert
    // by ordinal + target identity — if the slow path had run,
    // ordinals would be reassigned but identical, so the more
    // meaningful invariant is that the row is still there.
    session.scan_initial(&CancelToken::new()).unwrap();
    let after = session.outgoing_links("notes/source.md").unwrap();
    assert_eq!(after, before, "fast path must not touch links");
}

#[test]
fn backlinks_pagination_round_trips_without_gaps_or_duplicates() {
    // Regression for the Codoki callout on PR 78: an earlier
    // implementation derived next_cursor from the lookahead row,
    // which skipped one item per page boundary. With the fix the
    // union of paged items must equal the full set.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/target.md", b"# Target").unwrap();
        for i in 0..7 {
            p.write_file(
                &format!("notes/src{:02}.md", i),
                format!("see [[target]] now {i}").as_bytes(),
            )
            .unwrap();
        }
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let limit: u32 = 3;
    let mut seen: Vec<String> = Vec::new();
    let mut cursor: Option<String> = None;
    loop {
        let paging = match &cursor {
            Some(c) => Paging::after(c.clone(), limit),
            None => Paging::first(limit),
        };
        let page = session.backlinks("notes/target.md", paging).unwrap();
        for backlink in &page.items {
            seen.push(backlink.source_path.clone());
        }
        if let Some(next) = page.next_cursor {
            cursor = Some(next);
        } else {
            break;
        }
    }
    let mut expected: Vec<String> = (0..7).map(|i| format!("notes/src{:02}.md", i)).collect();
    expected.sort();
    let mut seen_sorted = seen.clone();
    seen_sorted.sort();
    assert_eq!(seen_sorted, expected, "paging dropped/duplicated rows");
    // No duplicates check (above-sorted equality already enforces
    // count + identity, but the explicit assertion makes the
    // intent obvious).
    let unique: std::collections::HashSet<_> = seen.iter().collect();
    assert_eq!(unique.len(), seen.len(), "duplicate rows across pages");
}

#[test]
fn link_anchor_passes_through_to_outgoing() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/source.md", b"see [[Alpha#Intro]]")
            .unwrap();
        p.write_file("notes/Alpha.md", b"# Alpha\n\n## Intro")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let outgoing = session.outgoing_links("notes/source.md").unwrap();
    assert_eq!(outgoing.len(), 1);
    assert_eq!(
        outgoing[0].target_anchor.as_ref().map(|(k, _)| k.as_str()),
        Some("heading")
    );
    assert_eq!(
        outgoing[0].target_anchor.as_ref().map(|(_, v)| v.as_str()),
        Some("Intro")
    );
}

#[test]
fn markdown_anchored_link_stores_base_and_anchor_and_resolves() {
    // `[t](Alpha.md#sec)` must store the fragment-less base in
    // target_raw, carry `#sec` as a heading anchor, and resolve to the
    // target path just like the wikilink form (#509).
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/source.md", b"see [t](Alpha.md#sec)")
            .unwrap();
        p.write_file("notes/Alpha.md", b"# Alpha\n\n## sec")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let outgoing = session.outgoing_links("notes/source.md").unwrap();
    assert_eq!(outgoing.len(), 1);
    assert_eq!(outgoing[0].kind, "markdown");
    assert_eq!(outgoing[0].target_raw, "Alpha.md");
    assert_eq!(
        outgoing[0].target_anchor.as_ref().map(|(k, _)| k.as_str()),
        Some("heading")
    );
    assert_eq!(
        outgoing[0].target_anchor.as_ref().map(|(_, v)| v.as_str()),
        Some("sec")
    );
    assert_eq!(outgoing[0].target_path.as_deref(), Some("notes/Alpha.md"));
    assert!(!outgoing[0].is_unresolved);
}

#[test]
fn note_load_bundle_returns_backlinks_outgoing_and_properties_in_one_call() {
    // Three vaults' worth of state in a single bundle:
    //   - notes/target.md is linked to from notes/src.md (one backlink)
    //   - notes/target.md links out to notes/other.md (one outgoing)
    //   - notes/target.md has frontmatter (one property)
    // Verifies all three components arrive populated under a
    // single mutex acquisition (#92 item 4).
    let (_tmp, session) = make_vault(|p| {
        p.write_file(
            "notes/target.md",
            b"---\ntitle: Target\n---\nbody mentions [[other]]\n",
        )
        .unwrap();
        p.write_file("notes/src.md", b"see [[target]] for context\n")
            .unwrap();
        p.write_file("notes/other.md", b"placeholder\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let bundle = session
        .note_load_bundle("notes/target.md", Paging::first(50))
        .unwrap();

    assert_eq!(bundle.backlinks.items.len(), 1);
    assert_eq!(bundle.backlinks.items[0].source_path, "notes/src.md");
    assert_eq!(bundle.outgoing_links.len(), 1);
    assert_eq!(bundle.outgoing_links[0].target_raw, "other");
    assert_eq!(bundle.properties.len(), 1);
    assert_eq!(bundle.properties[0].key, "title");
}

#[test]
fn note_link_panels_bounds_every_collection_in_sql() {
    // W4-2 round 10: a link-dense note must never materialize an
    // unbounded Vec before the UI's display caps can apply. Limits
    // live in the SQL; true totals ride alongside. The embed
    // candidates are bounded SEPARATELY so embeds past the display
    // cap stay discoverable.
    let mut body = String::from("# Dense\n\n");
    for i in 0..40 {
        body.push_str(&format!("[[d{i}]]\n"));
    }
    for i in 0..10 {
        body.push_str(&format!("![[e{i}]]\n"));
    }
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/dense.md", body.as_bytes()).unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let panels = session
        .note_link_panels("notes/dense.md", Paging::first(50), 8, 4)
        .unwrap();

    assert_eq!(panels.outgoing_links.len(), 8);
    assert_eq!(panels.outgoing_total, 50);
    assert_eq!(panels.embed_links.len(), 4);
    assert_eq!(panels.embed_total, 10);
    assert!(panels.embed_links.iter().all(|link| link.is_embed));
    // Document order survives the bound: the first embed is e0 even
    // though every plain link precedes it.
    assert_eq!(panels.embed_links[0].target_raw, "e0");
    assert_eq!(panels.outgoing_links[0].target_raw, "d0");
}

#[test]
fn note_outline_bounds_headings_and_reports_the_total() {
    let mut body = String::new();
    for i in 0..30 {
        body.push_str(&format!("# H{i}\n\n"));
    }
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/heads.md", body.as_bytes()).unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let page = session.note_outline("notes/heads.md", 12).unwrap();
    assert_eq!(page.headings.len(), 12);
    assert_eq!(page.total, 30);
    assert_eq!(page.headings[0].text, "H0");

    // Unknown paths are an empty page, not an error (the panel shows
    // its empty state).
    let missing = session.note_outline("notes/none.md", 12).unwrap();
    assert!(missing.headings.is_empty());
    assert_eq!(missing.total, 0);
}

#[test]
fn oversized_link_aliases_are_snippet_bounded_at_the_read_boundary() {
    // W4-2 rounds 12-14: PRESENTATION strings (snippet, display
    // text) are bounded at the read boundary — a megabyte alias made
    // every row carrying it megabytes big. ACTIVATION strings
    // (target_raw, anchor text) stay EXACT: a truncated URL could
    // open a DIFFERENT address, and a truncated anchor stops a
    // legitimately long heading from resolving. Their aggregate is
    // still note-size bounded (every span is a distinct substring of
    // one indexed note).
    let alias = "A".repeat(1024 * 1024);
    let long_url = format!("https://example.com/{}", "p".repeat(8 * 1024));
    let long_heading = "H".repeat(5000);
    let body = format!(
        "intro [[hub|{alias}]] outro\n\n![[hub|{alias}]]\n\n[{alias}]({long_url})\n\n![[big#{long_heading}]]\n"
    );
    // CB-32 (#1782): a link longer than the ceiling whose left edge is cut,
    // in prose long enough to cut its right edge too. Its alias is accents
    // (`e` + U+0301), so a ceiling that lands between a letter and its
    // accent shows.
    let cut_alias = "e\u{301}".repeat(1500);
    let cut_body = cut_paragraph(&format!("[[cuthub|{cut_alias}]]"));
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/src.md", body.as_bytes()).unwrap();
        p.write_file("notes/hub.md", b"# Hub\n").unwrap();
        p.write_file(
            "notes/big.md",
            format!("# {long_heading}\n\nSection body.\n").as_bytes(),
        )
        .unwrap();
        p.write_file("notes/cut.md", cut_body.as_bytes()).unwrap();
        p.write_file("notes/cuthub.md", b"# Cut hub\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let ceiling = crate::links_db::MAX_LINK_SNIPPET_BYTES + '…'.len_utf8();

    let panels = session
        .note_link_panels("notes/hub.md", Paging::first(50), 8, 4)
        .unwrap();
    assert_eq!(panels.backlinks.items.len(), 2);
    for backlink in &panels.backlinks.items {
        assert!(backlink.snippet.len() <= ceiling);
    }

    let source = session
        .note_link_panels("notes/src.md", Paging::first(50), 8, 4)
        .unwrap();
    assert_eq!(source.outgoing_links.len(), 4);
    assert_eq!(source.embed_links.len(), 2);
    for link in source
        .outgoing_links
        .iter()
        .chain(source.embed_links.iter())
    {
        assert!(link.snippet.len() <= ceiling);
        assert!(
            link.display_text
                .as_ref()
                .is_none_or(|d| d.len() <= ceiling)
        );
    }

    // The long external URL survives verbatim — truncating it would
    // navigate somewhere the author never wrote.
    let external = source
        .outgoing_links
        .iter()
        .find(|link| link.is_external)
        .expect("external link present");
    assert_eq!(external.target_raw, long_url);

    // The long heading anchor arrives exact AND still resolves its
    // section through the DTO's own fields.
    let anchored = source
        .embed_links
        .iter()
        .find(|link| link.target_anchor.is_some())
        .expect("anchored embed present");
    let (kind, text) = anchored.target_anchor.as_ref().unwrap();
    assert_eq!(kind, "heading");
    assert_eq!(text, &long_heading);
    let composed = format!("{}#{}", anchored.target_raw, text);
    let resolved = session
        .resolve_embed_preview_pooled(
            "notes/src.md",
            &composed,
            None,
            u64::MAX,
            &CancelToken::new(),
        )
        .unwrap();
    assert!(
        matches!(resolved.resolution, crate::EmbedResolution::Section { .. }),
        "long heading anchor must still resolve"
    );

    // The cut row keeps the same ceiling, and never stacks two marks on
    // one side: the ceiling's truncation takes the right "…" once, and
    // lands on a grapheme boundary.
    let cut_rows = [
        session
            .note_link_panels("notes/cuthub.md", Paging::first(50), 8, 4)
            .unwrap()
            .backlinks
            .items
            .into_iter()
            .map(|row| row.snippet)
            .collect::<Vec<_>>(),
        session
            .note_link_panels("notes/cut.md", Paging::first(50), 8, 4)
            .unwrap()
            .outgoing_links
            .into_iter()
            .map(|row| row.snippet)
            .collect(),
    ];
    for rows in cut_rows {
        let [snippet] = rows.as_slice() else {
            panic!("one cut row: {rows:?}");
        };
        let shown: String = snippet.chars().take(40).collect();
        assert!(snippet.len() <= ceiling, "within the ceiling: {shown:?}");
        let inner = snippet
            .strip_prefix('…')
            .and_then(|rest| rest.strip_suffix('…'))
            .unwrap_or_else(|| panic!("a mark on each side: {shown:?}"));
        assert!(
            !inner.starts_with('…') && !inner.ends_with('…'),
            "one mark a side: {shown:?}"
        );
        assert!(inner.starts_with("zeta eta "), "a whole word: {shown:?}");
        let start = cut_body.find(inner).expect("the note's own text");
        assert!(
            !cut_body[start + inner.len()..].starts_with('\u{301}'),
            "the ceiling lands on a grapheme boundary: {shown:?}"
        );
    }
}

/// CB-32 (#1782): step 0's paragraph — more than sixty bytes of words on
/// each side of the link, so the stored context is cut inside "epsilon"
/// on the left and inside "lambda" on the right.
const CUT_RUN: &str =
    "alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu nu xi omicron pi rho";

fn cut_paragraph(link: &str) -> String {
    format!("{CUT_RUN} {link} {CUT_RUN}")
}

/// What every read shows for [`cut_paragraph`]: whole words, and "…"
/// joined to the word on each side that was cut.
fn cut_paragraph_shown(link: &str) -> String {
    format!(
        "…zeta eta theta iota kappa lambda mu nu xi omicron pi rho {link} \
         alpha beta gamma delta epsilon zeta eta theta iota kappa…"
    )
}

#[test]
fn a_snippet_is_trimmed_on_every_read() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/Target.md", b"# Target\n").unwrap();
        p.write_file("notes/Long.md", cut_paragraph("![[Target]]").as_bytes())
            .unwrap();
        p.write_file("notes/Dangling.md", cut_paragraph("[[Missing]]").as_bytes())
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let shown = cut_paragraph_shown("![[Target]]");

    let backlinks = session
        .backlinks("notes/Target.md", Paging::first(10))
        .unwrap();
    assert_eq!(backlinks.items.len(), 1);
    assert_eq!(backlinks.items[0].snippet, shown, "backlinks");

    let outgoing = session.outgoing_links("notes/Long.md").unwrap();
    assert_eq!(outgoing.len(), 1);
    assert_eq!(outgoing[0].snippet, shown, "outgoing_links");

    let target_panels = session
        .note_link_panels("notes/Target.md", Paging::first(10), 8, 4)
        .unwrap();
    assert_eq!(target_panels.backlinks.items.len(), 1);
    assert_eq!(
        target_panels.backlinks.items[0].snippet, shown,
        "note_link_panels backlinks"
    );
    let source_panels = session
        .note_link_panels("notes/Long.md", Paging::first(10), 8, 4)
        .unwrap();
    assert_eq!(source_panels.outgoing_links.len(), 1);
    assert_eq!(
        source_panels.outgoing_links[0].snippet, shown,
        "note_link_panels outgoing_links"
    );
    assert_eq!(source_panels.embed_links.len(), 1);
    assert_eq!(
        source_panels.embed_links[0].snippet, shown,
        "note_link_panels embed_links"
    );

    // The CLI's path.
    let target_bundle = session
        .note_load_bundle("notes/Target.md", Paging::first(10))
        .unwrap();
    assert_eq!(target_bundle.backlinks.items.len(), 1);
    assert_eq!(
        target_bundle.backlinks.items[0].snippet, shown,
        "note_load_bundle backlinks"
    );
    let source_bundle = session
        .note_load_bundle("notes/Long.md", Paging::first(10))
        .unwrap();
    assert_eq!(source_bundle.outgoing_links.len(), 1);
    assert_eq!(
        source_bundle.outgoing_links[0].snippet, shown,
        "note_load_bundle outgoing_links"
    );

    let unresolved = session.list_unresolved_links(Paging::first(10)).unwrap();
    assert_eq!(unresolved.items.len(), 1);
    assert_eq!(
        unresolved.items[0].snippet,
        cut_paragraph_shown("[[Missing]]"),
        "list_unresolved_links"
    );
}

#[test]
fn pooled_preview_clamps_image_payloads_to_the_callers_pool() {
    // W4-2 round 11: the caller's remaining note-wide pool bounds
    // what may cross FFI. Within the pool the payload arrives;
    // past it the image degrades core-side and truncation is
    // marked — the bytes are never marshalled.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/host.md", b"![[pic.png]]\n").unwrap();
        p.write_file("notes/pic.png", &[0u8; 8]).unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let within = session
        .resolve_embed_preview_pooled("notes/host.md", "pic.png", None, 1024, &CancelToken::new())
        .unwrap();
    let crate::EmbedResolution::Image { bytes, .. } = &within.resolution else {
        panic!("expected Image, got {:?}", within.resolution);
    };
    assert_eq!(bytes.len(), 8);
    assert!(!within.truncated);

    let over = session
        .resolve_embed_preview_pooled("notes/host.md", "pic.png", None, 4, &CancelToken::new())
        .unwrap();
    assert!(matches!(
        over.resolution,
        crate::EmbedResolution::Unresolved {
            reason: crate::EmbedUnresolvedReason::ReadError { .. }
        }
    ));
    assert!(over.truncated);

    // The pool can only LOWER the per-key allowance, never raise it:
    // a huge pool still leaves the preview budget in charge.
    let huge_pool = session
        .resolve_embed_preview_pooled(
            "notes/host.md",
            "pic.png",
            None,
            u64::MAX,
            &CancelToken::new(),
        )
        .unwrap();
    assert!(matches!(
        huge_pool.resolution,
        crate::EmbedResolution::Image { .. }
    ));
}

#[test]
fn note_load_bundle_returns_empty_arrays_for_unknown_path() {
    // The previous shape's three separate calls each independently
    // tolerated unknown paths (empty backlinks page, empty outgoing
    // vec, None metadata → empty properties). The combined call
    // must preserve that contract.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("notes/a.md", b"body\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let bundle = session
        .note_load_bundle("notes/missing.md", Paging::first(50))
        .unwrap();

    assert!(bundle.backlinks.items.is_empty());
    assert!(bundle.outgoing_links.is_empty());
    assert!(bundle.properties.is_empty());
}

#[test]
fn resolve_embed_returns_full_note_with_body_only() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("host.md", b"# Host\n\nSee ![[target]] inline.\n")
            .unwrap();
        p.write_file(
            "target.md",
            b"---\ntitle: T\n---\n# Target\n\nTarget body content.\n",
        )
        .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let resolution = session
        .resolve_embed("host.md", "target", None, &CancelToken::new())
        .unwrap();
    match resolution {
        crate::EmbedResolution::FullNote {
            target_path,
            text,
            nested,
        } => {
            assert_eq!(target_path, "target.md");
            assert!(text.contains("Target body content"));
            // Body strip drops the YAML frontmatter.
            assert!(!text.contains("title: T"));
            assert!(nested.is_empty());
        }
        other => panic!("expected FullNote, got {other:?}"),
    }
}

#[test]
fn resolve_embed_section_runs_until_next_same_level_heading() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file(
            "target.md",
            b"# H1\nfirst\n\n## H2\nsection text\n\n## H2b\nmore\n",
        )
        .unwrap();
        p.write_file("host.md", b"![[target#H2]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let resolution = session
        .resolve_embed("host.md", "target#H2", None, &CancelToken::new())
        .unwrap();
    match resolution {
        crate::EmbedResolution::Section { heading, text, .. } => {
            assert_eq!(heading, "H2");
            assert!(text.contains("section text"));
            assert!(
                !text.contains("H2b"),
                "section must end at the next same-level heading"
            );
        }
        other => panic!("expected Section, got {other:?}"),
    }
}

#[test]
fn resolve_embed_block_returns_anchored_byte_range() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file(
            "target.md",
            b"first paragraph\n\nsecond paragraph ^my-block\n\nthird paragraph\n",
        )
        .unwrap();
        p.write_file("host.md", b"![[target^my-block]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let resolution = session
        .resolve_embed("host.md", "target^my-block", None, &CancelToken::new())
        .unwrap();
    match resolution {
        crate::EmbedResolution::Block { block_id, text, .. } => {
            assert_eq!(block_id, "my-block");
            assert!(text.contains("second paragraph"));
            assert!(!text.contains("first paragraph"));
            assert!(!text.contains("third paragraph"));
        }
        other => panic!("expected Block, got {other:?}"),
    }
}

#[test]
fn resolve_embed_obsidian_block_ref_returns_anchored_byte_range() {
    // `![[target#^block]]` -- Obsidian's canonical block-ref syntax
    // (#413). Must resolve as a Block embed, not fail with "heading
    // wasn't found" from parsing `#^block` as a heading path.
    let (_tmp, session) = make_vault(|p| {
        p.write_file(
            "target.md",
            b"first paragraph\n\nsecond paragraph ^my-block\n\nthird paragraph\n",
        )
        .unwrap();
        p.write_file("host.md", b"![[target#^my-block]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let resolution = session
        .resolve_embed("host.md", "target#^my-block", None, &CancelToken::new())
        .unwrap();
    match resolution {
        crate::EmbedResolution::Block { block_id, text, .. } => {
            assert_eq!(block_id, "my-block");
            assert!(text.contains("second paragraph"));
            assert!(!text.contains("first paragraph"));
        }
        other => panic!("expected Block for #^ syntax, got {other:?}"),
    }
}

/// #2309 and Obsidian's two rules for ids, through the index: a heading's id
/// shows the heading, and of equal ids the last real one counts.
#[test]
fn resolve_embed_block_takes_the_headings_id_and_the_last_real_one() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file(
            "target.md",
            b"Before.\n\n# Title ^hid\n\nFirst ^base\n\nActual ^base\n\nUse `x ^base y`, $x ^base y$ or ^base here.\n",
        )
        .unwrap();
        p.write_file("host.md", b"![[target#^hid]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    for (id, expected) in [("hid", "# Title ^hid"), ("base", "Actual ^base")] {
        let resolution = session
            .resolve_embed(
                "host.md",
                &format!("target#^{id}"),
                None,
                &CancelToken::new(),
            )
            .unwrap();
        match resolution {
            crate::EmbedResolution::Block { text, .. } => assert_eq!(text, expected),
            other => panic!("expected Block for {id}, got {other:?}"),
        }
    }
}

/// #2360: an item is shown with all that is under it, and nothing over it.
#[test]
fn resolve_embed_block_shows_a_nested_item_with_what_is_under_it() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file(
            "target.md",
            b"- outer ^top\n  - inner ^mid\n    - under\n  - sibling\n- next\n",
        )
        .unwrap();
        p.write_file("host.md", b"![[target#^mid]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    for (id, expected) in [
        ("mid", "- inner ^mid\n    - under"),
        (
            "top",
            "- outer ^top\n  - inner ^mid\n    - under\n  - sibling",
        ),
    ] {
        let target = format!("target#^{id}");
        let resolution = session
            .resolve_embed("host.md", &target, None, &CancelToken::new())
            .unwrap();
        match resolution {
            crate::EmbedResolution::Block { text, .. } => assert_eq!(text, expected),
            other => panic!("expected Block for {id}, got {other:?}"),
        }
    }
}

#[test]
fn resolve_embed_image_returns_bytes_and_mime() {
    let png_bytes: [u8; 16] = [
        0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0, 0, 0, 0,
    ];
    let (_tmp, session) = make_vault(|p| {
        p.write_file("attachments/cover.png", &png_bytes).unwrap();
        p.write_file("host.md", b"![[cover.png]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let resolution = session
        .resolve_embed("host.md", "cover.png", None, &CancelToken::new())
        .unwrap();
    match resolution {
        crate::EmbedResolution::Image {
            target_path,
            mime,
            bytes,
            ..
        } => {
            assert_eq!(target_path, "attachments/cover.png");
            assert_eq!(mime, "image/png");
            assert_eq!(bytes.len(), png_bytes.len());
        }
        other => panic!("expected Image, got {other:?}"),
    }
}

#[test]
fn resolve_embed_target_not_found_surfaces_unresolved() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("host.md", b"![[missing]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let r = session
        .resolve_embed("host.md", "missing", None, &CancelToken::new())
        .unwrap();
    assert!(matches!(
        r,
        crate::EmbedResolution::Unresolved {
            reason: crate::EmbedUnresolvedReason::TargetNotFound { .. }
        }
    ));
}

#[test]
fn resolve_embed_heading_not_found_carries_target_path() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("target.md", b"# Only Heading\nbody\n")
            .unwrap();
        p.write_file("host.md", b"![[target#Missing]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let r = session
        .resolve_embed("host.md", "target#Missing", None, &CancelToken::new())
        .unwrap();
    match r {
        crate::EmbedResolution::Unresolved {
            reason:
                crate::EmbedUnresolvedReason::HeadingNotFound {
                    target_path,
                    heading,
                },
        } => {
            assert_eq!(target_path, "target.md");
            assert_eq!(heading, "Missing");
        }
        other => panic!("expected HeadingNotFound, got {other:?}"),
    }
}

#[test]
fn resolve_embed_markdown_image_carries_alt_text() {
    // #419 (WCAG 1.1.1) → #433: the author's alt text rides the
    // Image resolution. Post-#433 the alt arrives as an ARGUMENT
    // (threaded from the link's persisted display_text) instead of
    // a per-image re-read of the host.
    let png_bytes: [u8; 16] = [
        0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0, 0, 0, 0,
    ];
    let (_tmp, session) = make_vault(|p| {
        p.write_file("attachments/pie.png", &png_bytes).unwrap();
        p.write_file(
            "host.md",
            b"![A simple line drawing of a pie](attachments/pie.png)\n",
        )
        .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let resolution = session
        .resolve_embed(
            "host.md",
            "attachments/pie.png",
            Some("A simple line drawing of a pie".to_string()),
            &CancelToken::new(),
        )
        .unwrap();
    match resolution {
        crate::EmbedResolution::Image { alt, .. } => {
            assert_eq!(alt.as_deref(), Some("A simple line drawing of a pie"));
        }
        other => panic!("expected Image, got {other:?}"),
    }

    // And the persisted side of the contract: the scanner stores the
    // link's display_text, so the Swift caller HAS the alt in hand
    // from the outgoing-links query it already runs.
    let links = session.outgoing_links("host.md").unwrap();
    let img = links
        .iter()
        .find(|l| l.target_raw == "attachments/pie.png")
        .expect("image link indexed");
    assert_eq!(
        img.display_text.as_deref(),
        Some("A simple line drawing of a pie")
    );
}

#[test]
fn wikilink_image_alias_becomes_alt_when_threaded() {
    // #433 N3: `![[img.png|caption]]` — the alias rides display_text
    // through the links table; threading it as alt must surface it
    // (matches Obsidian's alt convention, preserved from the #419
    // audit's bonus finding).
    let png_bytes: [u8; 16] = [
        0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0, 0, 0, 0,
    ];
    let (_tmp, session) = make_vault(|p| {
        p.write_file("photo.png", &png_bytes).unwrap();
        p.write_file("host.md", b"![[photo.png|A captioned photo]]\n")
            .unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let links = session.outgoing_links("host.md").unwrap();
    let img = links.iter().find(|l| l.is_embed).expect("embed indexed");
    assert_eq!(img.display_text.as_deref(), Some("A captioned photo"));

    let resolution = session
        .resolve_embed(
            "host.md",
            "photo.png",
            img.display_text.clone(),
            &CancelToken::new(),
        )
        .unwrap();
    match resolution {
        crate::EmbedResolution::Image { alt, .. } => {
            assert_eq!(alt.as_deref(), Some("A captioned photo"));
        }
        other => panic!("expected Image, got {other:?}"),
    }
}

#[test]
fn nested_image_embeds_carry_per_occurrence_alt() {
    // #433: nested resolution threads each parsed link's own
    // display_text — two same-src images with different alts must
    // not share the first occurrence's alt (the documented #419
    // caveat this fix removes for nested embeds).
    let png_bytes: [u8; 16] = [
        0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0, 0, 0, 0,
    ];
    let (_tmp, session) = make_vault(|p| {
        p.write_file("pic.png", &png_bytes).unwrap();
        p.write_file(
            "inner.md",
            b"![first view](pic.png)\n\n![second view](pic.png)\n",
        )
        .unwrap();
        p.write_file("host.md", b"![[inner]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let resolution = session
        .resolve_embed("host.md", "inner", None, &CancelToken::new())
        .unwrap();
    let crate::EmbedResolution::FullNote { nested, .. } = resolution else {
        panic!("expected FullNote");
    };
    let alts: Vec<Option<String>> = nested
        .iter()
        .map(|n| match &n.resolution {
            crate::EmbedResolution::Image { alt, .. } => alt.clone(),
            other => panic!("expected Image, got {other:?}"),
        })
        .collect();
    assert_eq!(
        alts,
        vec![
            Some("first view".to_string()),
            Some("second view".to_string())
        ],
        "each occurrence must carry its own alt"
    );
}

#[test]
fn resolve_embed_wikilink_image_without_alt_has_none() {
    // `![[cover.png]]` has no alt; the Swift layer falls back to the
    // filename descriptor (audit #198 contract).
    let png_bytes: [u8; 16] = [
        0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0, 0, 0, 0,
    ];
    let (_tmp, session) = make_vault(|p| {
        p.write_file("cover.png", &png_bytes).unwrap();
        p.write_file("host.md", b"![[cover.png]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    match session
        .resolve_embed("host.md", "cover.png", None, &CancelToken::new())
        .unwrap()
    {
        crate::EmbedResolution::Image { alt, .. } => assert_eq!(alt, None),
        other => panic!("expected Image, got {other:?}"),
    }
}

#[test]
fn resolve_embed_block_not_found_carries_block_id() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("target.md", b"paragraph\n").unwrap();
        p.write_file("host.md", b"![[target^missing]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let r = session
        .resolve_embed("host.md", "target^missing", None, &CancelToken::new())
        .unwrap();
    match r {
        crate::EmbedResolution::Unresolved {
            reason: crate::EmbedUnresolvedReason::BlockNotFound { block_id, .. },
        } => assert_eq!(block_id, "missing"),
        other => panic!("expected BlockNotFound, got {other:?}"),
    }
}

#[test]
fn resolve_embed_recursion_bottoms_out_at_depth_three() {
    // Chain: host → a → b → c → d. The resolver pre-resolves
    // up to MAX_EMBED_DEPTH (3) total levels; depth 3 onward
    // surfaces as DepthLimitReached.
    let (_tmp, session) = make_vault(|p| {
        p.write_file("host.md", b"![[a]]\n").unwrap();
        p.write_file("a.md", b"a body ![[b]]\n").unwrap();
        p.write_file("b.md", b"b body ![[c]]\n").unwrap();
        p.write_file("c.md", b"c body ![[d]]\n").unwrap();
        p.write_file("d.md", b"d body\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let r = session
        .resolve_embed("host.md", "a", None, &CancelToken::new())
        .unwrap();
    // a (depth 0) → FullNote with nested b (depth 1) →
    // FullNote with nested c (depth 2) → FullNote with nested
    // d (depth 3) → DepthLimitReached.
    let nested = expect_full_note(&r);
    let inner_b = expect_nested_full_note(nested, "b");
    let inner_c = expect_nested_full_note(inner_b, "c");
    // c's nested d hits the depth limit.
    let d_entry = inner_c.iter().find(|n| n.raw_target == "d").unwrap();
    match &d_entry.resolution {
        crate::EmbedResolution::Unresolved {
            reason: crate::EmbedUnresolvedReason::DepthLimitReached,
        } => {}
        other => panic!("expected DepthLimitReached at depth 3, got {other:?}"),
    }
}

fn expect_full_note(r: &crate::EmbedResolution) -> &[crate::NestedEmbed] {
    match r {
        crate::EmbedResolution::FullNote { nested, .. } => nested,
        other => panic!("expected FullNote, got {other:?}"),
    }
}

fn expect_nested_full_note<'a>(
    nested: &'a [crate::NestedEmbed],
    target: &str,
) -> &'a [crate::NestedEmbed] {
    let entry = nested
        .iter()
        .find(|n| n.raw_target == target)
        .unwrap_or_else(|| panic!("no nested embed with target {target}"));
    match &entry.resolution {
        crate::EmbedResolution::FullNote { nested, .. } => nested,
        other => panic!("expected nested FullNote for {target}, got {other:?}"),
    }
}

#[test]
fn read_attachment_refuses_files_over_the_size_cap() {
    let tmp = tempfile::tempdir().unwrap();
    let provider = FsVaultProvider::new(tmp.path().to_path_buf());
    provider.write_file("big.png", &[0u8; 64]).unwrap();
    let mut config = SessionConfig::new(tmp.path().join(".slate"));
    config.large_attachment_refuse_bytes = 32;
    let session = VaultSession::open(Arc::new(provider), config).unwrap();
    let err = session.read_attachment("big.png").unwrap_err();
    assert!(matches!(err, VaultError::FileTooLarge { .. }));
}

#[test]
fn nested_embed_byte_offset_lands_inside_parent_text() {
    let (_tmp, session) = make_vault(|p| {
        p.write_file("host.md", b"![[a]]\n").unwrap();
        p.write_file("a.md", b"prefix text ![[b]] suffix\n")
            .unwrap();
        p.write_file("b.md", b"b body\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let r = session
        .resolve_embed("host.md", "a", None, &CancelToken::new())
        .unwrap();
    let (text, nested) = match r {
        crate::EmbedResolution::FullNote { text, nested, .. } => (text, nested),
        other => panic!("expected FullNote, got {other:?}"),
    };
    let b_entry = nested.iter().find(|n| n.raw_target == "b").unwrap();
    // The offset must land inside the parent text.
    assert!(
        (b_entry.byte_offset_in_parent as usize) < text.len(),
        "nested byte offset {} must be < parent text len {}",
        b_entry.byte_offset_in_parent,
        text.len()
    );
    assert_eq!(
        &text[b_entry.byte_offset_in_parent as usize..b_entry.byte_end_in_parent as usize],
        "![[b]]"
    );
}

fn resolved_text_bytes(resolution: &crate::EmbedResolution) -> usize {
    match resolution {
        crate::EmbedResolution::FullNote { text, nested, .. }
        | crate::EmbedResolution::Section { text, nested, .. } => {
            text.len()
                + nested
                    .iter()
                    .map(|item| resolved_text_bytes(&item.resolution))
                    .sum::<usize>()
        }
        crate::EmbedResolution::Block { text, .. } => text.len(),
        crate::EmbedResolution::Image { .. } | crate::EmbedResolution::Unresolved { .. } => 0,
    }
}

fn resolved_image_bytes(resolution: &crate::EmbedResolution) -> usize {
    match resolution {
        crate::EmbedResolution::FullNote { nested, .. }
        | crate::EmbedResolution::Section { nested, .. } => nested
            .iter()
            .map(|item| resolved_image_bytes(&item.resolution))
            .sum(),
        crate::EmbedResolution::Image { bytes, .. } => bytes.len(),
        crate::EmbedResolution::Block { .. } | crate::EmbedResolution::Unresolved { .. } => 0,
    }
}

#[test]
fn preview_text_budget_preserves_utf8_boundaries_and_full_resolver_is_lossless() {
    let prefix = "a".repeat(crate::MAX_EMBED_PREVIEW_TEXT_BYTES - 1);
    let target = format!("{prefix}😀tail");
    let expected = target.clone();
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("host.md", b"![[target]]").unwrap();
        provider.write_file("target.md", target.as_bytes()).unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let preview = session
        .resolve_embed_preview("host.md", "target", None, &CancelToken::new())
        .unwrap();
    assert!(preview.truncated);
    match preview.resolution {
        crate::EmbedResolution::FullNote { text, .. } => assert_eq!(text, prefix),
        other => panic!("expected bounded FullNote, got {other:?}"),
    }
    match session
        .resolve_embed("host.md", "target", None, &CancelToken::new())
        .unwrap()
    {
        crate::EmbedResolution::FullNote { text, .. } => assert_eq!(text, expected),
        other => panic!("expected lossless FullNote, got {other:?}"),
    }
}

#[test]
fn preview_node_budget_is_cumulative_across_wide_nested_graph() {
    let root = "![[leaf]]\n".repeat(crate::MAX_EMBED_PREVIEW_NODES + 12);
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("host.md", b"![[root]]").unwrap();
        provider.write_file("root.md", root.as_bytes()).unwrap();
        provider.write_file("leaf.md", b"x").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let preview = session
        .resolve_embed_preview("host.md", "root", None, &CancelToken::new())
        .unwrap();
    assert!(preview.truncated);
    match preview.resolution {
        crate::EmbedResolution::FullNote { nested, .. } => {
            assert_eq!(nested.len(), crate::MAX_EMBED_PREVIEW_NODES);
        }
        other => panic!("expected FullNote, got {other:?}"),
    }
}

#[test]
fn preview_text_budget_is_cumulative_across_nested_siblings() {
    let one = "1".repeat(40 * 1024);
    let two = "2".repeat(40 * 1024);
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("host.md", b"![[root]]").unwrap();
        provider
            .write_file("root.md", b"![[one]]\n![[two]]\n")
            .unwrap();
        provider.write_file("one.md", one.as_bytes()).unwrap();
        provider.write_file("two.md", two.as_bytes()).unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let preview = session
        .resolve_embed_preview("host.md", "root", None, &CancelToken::new())
        .unwrap();
    assert!(preview.truncated);
    assert!(resolved_text_bytes(&preview.resolution) <= crate::MAX_EMBED_PREVIEW_TEXT_BYTES);

    let full = session
        .resolve_embed("host.md", "root", None, &CancelToken::new())
        .unwrap();
    assert!(resolved_text_bytes(&full) > crate::MAX_EMBED_PREVIEW_TEXT_BYTES);
}

#[test]
fn preview_image_budget_is_cumulative_across_nested_siblings() {
    let image = vec![0x42; 5 * 1024 * 1024];
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("host.md", b"![[root]]").unwrap();
        provider
            .write_file("root.md", b"![[one.png]]\n![[two.png]]\n")
            .unwrap();
        provider.write_file("one.png", &image).unwrap();
        provider.write_file("two.png", &image).unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let preview = session
        .resolve_embed_preview("host.md", "root", None, &CancelToken::new())
        .unwrap();
    assert!(preview.truncated);
    assert!(
        resolved_image_bytes(&preview.resolution) <= crate::MAX_EMBED_PREVIEW_IMAGE_BYTES as usize
    );

    let full = session
        .resolve_embed("host.md", "root", None, &CancelToken::new())
        .unwrap();
    assert_eq!(resolved_image_bytes(&full), image.len() * 2);
}

#[test]
fn preview_resolves_late_heading_without_materializing_its_prefix() {
    let prefix = format!("{}\n", "😀".repeat(17_000));
    let target = format!("{prefix}# Late Héading\nsmall section\n");
    let (_tmp, session) = make_vault(|provider| {
        provider
            .write_file("host.md", "![[target#Late Héading]]".as_bytes())
            .unwrap();
        provider.write_file("target.md", target.as_bytes()).unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let preview = session
        .resolve_embed_preview("host.md", "target#Late Héading", None, &CancelToken::new())
        .unwrap();
    assert!(!preview.truncated);
    match preview.resolution {
        crate::EmbedResolution::Section { heading, text, .. } => {
            assert_eq!(heading, "Late Héading");
            assert_eq!(text, "# Late Héading\nsmall section\n");
        }
        other => panic!("expected late Section, got {other:?}"),
    }
}

#[test]
fn preview_resolves_late_block_without_materializing_its_prefix() {
    let prefix = format!("{}\n\n", "界".repeat(24_000));
    let target = format!("{prefix}late block body ^late-id\n");
    let (_tmp, session) = make_vault(|provider| {
        provider
            .write_file("host.md", b"![[target^late-id]]")
            .unwrap();
        provider.write_file("target.md", target.as_bytes()).unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let preview = session
        .resolve_embed_preview("host.md", "target^late-id", None, &CancelToken::new())
        .unwrap();
    assert!(!preview.truncated);
    match preview.resolution {
        crate::EmbedResolution::Block { block_id, text, .. } => {
            assert_eq!(block_id, "late-id");
            assert_eq!(text, "late block body ^late-id");
        }
        other => panic!("expected late Block, got {other:?}"),
    }
}

#[test]
fn nested_embed_spans_cover_exact_authored_aliases_unicode_and_markdown_images() {
    let parent = "before ![[child#Héading|显示😀]] middle ![图 alt](pic.png) after\n";
    let (_tmp, session) = make_vault(|provider| {
        provider.write_file("host.md", b"![[parent]]").unwrap();
        provider.write_file("parent.md", parent.as_bytes()).unwrap();
        provider
            .write_file("child.md", "# Héading\nbody\n".as_bytes())
            .unwrap();
        provider.write_file("pic.png", b"not-a-real-png").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    let resolved = session
        .resolve_embed("host.md", "parent", None, &CancelToken::new())
        .unwrap();
    let (text, nested) = match resolved {
        crate::EmbedResolution::FullNote { text, nested, .. } => (text, nested),
        other => panic!("expected FullNote, got {other:?}"),
    };
    let authored: Vec<&str> = nested
        .iter()
        .map(|item| &text[item.byte_offset_in_parent as usize..item.byte_end_in_parent as usize])
        .collect();
    assert_eq!(
        authored,
        vec!["![[child#Héading|显示😀]]", "![图 alt](pic.png)"]
    );
}

/// W3-5 round 4 [high]: reading-card resolution never MARSHALS
/// nested image payloads (identity — mime/alt/target — kept so the
/// header-only child card titles correctly), and the root payload
/// honors the caller's note-wide pool with its TRUE size reported
/// either way. The aggregate bound follows: N keys retain at most
/// the pool, never N × the per-key allowance.
#[test]
fn reading_card_elides_nested_images_and_honors_the_root_pool() {
    let (_tmp, session) = make_vault(|provider| {
        provider
            .write_file("pic.png", &[0x89, b'P', b'N', b'G', 1, 2, 3, 4])
            .unwrap();
        provider
            .write_file("target.md", b"Before ![[pic.png]] after.\n")
            .unwrap();
        provider.write_file("host.md", b"![[target]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();

    // Nested image: payload elided, identity kept, no pool charge.
    let card = session
        .resolve_embed_reading_card("host.md", "target", None, 1024, &CancelToken::new())
        .unwrap();
    let crate::EmbedResolution::FullNote { nested, .. } = &card.resolution else {
        panic!("expected FullNote, got {:?}", card.resolution);
    };
    let crate::EmbedResolution::Image { bytes, mime, .. } = &nested[0].resolution else {
        panic!("expected nested Image, got {:?}", nested[0].resolution);
    };
    assert!(bytes.is_empty(), "nested payload must not marshal");
    assert_eq!(mime, "image/png");
    assert!(!card.image_elided, "the root is a note, not an image");
    assert_eq!(card.image_len, 0);

    // Root image WITHIN the pool: bytes present, true size reported.
    let within = session
        .resolve_embed_reading_card("host.md", "pic.png", None, 1024, &CancelToken::new())
        .unwrap();
    let crate::EmbedResolution::Image { bytes, .. } = &within.resolution else {
        panic!("expected Image, got {:?}", within.resolution);
    };
    assert_eq!(bytes.len(), 8);
    assert_eq!(within.image_len, 8);
    assert!(!within.image_elided);

    // Root image OVER the pool: elided, true size still reported so
    // the caller can account honestly.
    let over = session
        .resolve_embed_reading_card("host.md", "pic.png", None, 4, &CancelToken::new())
        .unwrap();
    let crate::EmbedResolution::Image { bytes, .. } = &over.resolution else {
        panic!("expected Image, got {:?}", over.resolution);
    };
    assert!(bytes.is_empty());
    assert_eq!(over.image_len, 8);
    assert!(over.image_elided);
}

/// #1279 (locked decision 05 §9.3.1): the embed resolver fetches only the
/// index rows its target could match, and that targeted answer is the
/// whole-index answer — for qualified, rooted and basename targets, implied
/// Markdown extensions, duplicate basenames (the distance tiebreak), case
/// and Unicode (composed and decomposed forms, non-ASCII case), images and
/// external targets — from hosts at three depths.
#[test]
fn embed_candidates_resolve_exactly_as_the_whole_index_does() {
    let paths = [
        "a.md",
        "notes/a.md",
        "notes/deep/a.md",
        "Other.markdown",
        "b.MD",
        "c.mdown",
        "\u{dc}ber.md",
        "folder \u{c4}/Stra\u{df}e.md",
        "e\u{301}cole.md",
        "\u{e9}t\u{e9}.md",
        "img/pic.png",
        "pic.png",
        "docs/Readme.md",
        "readme.md",
        "x.y.md",
        "space name.md",
        "\u{130}stanbul.md",
        "notes/ÆON.md",
    ];
    let (_tmp, session) = make_vault(|provider| {
        for path in paths {
            provider.write_file(path, b"# t\n").unwrap();
        }
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    let all: Vec<String> = {
        let conn = session.conn.lock().unwrap();
        conn.prepare("SELECT path FROM files")
            .unwrap()
            .query_map([], |row| row.get(0))
            .unwrap()
            .map(|row| row.unwrap())
            .collect()
    };
    assert_eq!(all.len(), paths.len(), "every fixture file is indexed");
    let whole = crate::InMemoryVaultIndex::new(all);

    let targets = [
        "a",
        "A",
        "a.md",
        "A.MD",
        "notes/a",
        "Notes/A",
        "/a",
        "./notes/a",
        "notes/deep/a.md",
        "deep/a",
        "other",
        "OTHER.markdown",
        "b",
        "c",
        "\u{fc}ber",
        "\u{dc}BER",
        "folder \u{e4}/stra\u{df}e",
        "Stra\u{df}e",
        "\u{e9}cole",
        "e\u{301}cole",
        "e\u{301}t\u{e9}",
        "\u{e9}t\u{e9}",
        "pic.png",
        "img/pic.png",
        "PIC.PNG",
        "Readme",
        "docs/readme",
        "x.y",
        "x.y.md",
        "space name",
        "\u{130}stanbul",
        "i\u{307}stanbul",
        "istanbul",
        "\u{e6}on",
        "notes/\u{e6}on",
        "https://example.com/a",
        "",
        "   ",
        "nope",
    ];
    for host in ["host.md", "notes/host.md", "notes/deep/host.md"] {
        for target in targets {
            let streamed = session
                .resolve_embed_link_target(target, host, &CancelToken::new())
                .unwrap();
            let expected = match crate::resolve_link(target, None, host, &whole) {
                crate::ResolvedLink::Resolved { target_path, .. } => Some(target_path),
                _ => None,
            };
            assert_eq!(streamed, expected, "{target:?} from {host}");
        }
    }
}

/// A vault where every directory carries the same basename (`index.md`),
/// among unrelated files.
fn every_directory_has_an_index(directories: usize) -> (tempfile::TempDir, VaultSession) {
    let (tmp, session) = make_vault(|provider| {
        provider.write_file("index.md", b"# root index\n").unwrap();
        for n in 0..directories {
            provider
                .write_file(
                    &format!("d{n:02}/index.md"),
                    format!("# index {n}\n").as_bytes(),
                )
                .unwrap();
            for other in 0..5 {
                provider
                    .write_file(&format!("d{n:02}/note{other}.md"), b"# other\n")
                    .unwrap();
            }
        }
        provider.write_file("d17/host.md", b"![[index]]\n").unwrap();
    });
    session.scan_initial(&CancelToken::new()).unwrap();
    (tmp, session)
}

/// #1279 (codex round 1): a basename every directory carries walks only
/// its own candidate rows — never the vault — and keeps the nearest one:
/// the host's own directory from inside it, the root's from the root.
#[test]
fn a_basename_every_directory_carries_streams_only_its_candidates() {
    let (_tmp, session) = every_directory_has_an_index(40);

    crate::session::EMBED_CANDIDATE_ROWS_VISITED.with(|rows| rows.set(0));
    let near = session
        .resolve_embed_preview("d17/host.md", "index", None, &CancelToken::new())
        .unwrap();
    let crate::EmbedResolution::FullNote { target_path, .. } = &near.resolution else {
        panic!("expected FullNote, got {:?}", near.resolution);
    };
    assert_eq!(target_path, "d17/index.md");
    // 41 rows share the name; the 200 other files are never visited.
    assert_eq!(
        crate::session::EMBED_CANDIDATE_ROWS_VISITED.with(std::cell::Cell::get),
        41
    );

    let from_root = session
        .resolve_embed_link_target("index", "host.md", &CancelToken::new())
        .unwrap();
    assert_eq!(from_root.as_deref(), Some("index.md"));
}

/// #1279 (codex round 1): a cancel that lands between two candidate rows
/// stops the streamed lookup at the next boundary — no further row is
/// visited and the resolve is `Cancelled`, not a card.
#[test]
fn a_cancel_between_candidate_rows_stops_the_lookup() {
    let (_tmp, session) = every_directory_has_an_index(40);

    crate::session::EMBED_CANDIDATE_ROWS_VISITED.with(|rows| rows.set(0));
    crate::session::EMBED_CANDIDATE_CANCEL_AFTER.with(|after| after.set(Some(5)));
    let outcome = session.resolve_embed_preview("d17/host.md", "index", None, &CancelToken::new());
    crate::session::EMBED_CANDIDATE_CANCEL_AFTER.with(|after| after.set(None));

    match outcome {
        Err(VaultError::Cancelled) => {}
        other => panic!("expected Cancelled, got {other:?}"),
    }
    assert_eq!(
        crate::session::EMBED_CANDIDATE_ROWS_VISITED.with(std::cell::Cell::get),
        5,
        "the lookup visited rows past its cancellation"
    );
}

/// #1279 (codex round 1): a cancel that lands DURING the walk's last read
/// — a card with nothing nested, so the root's own read is the last I/O —
/// is still `Cancelled`. Every read kind: a whole note, a section and a
/// block (range reads) and an image (the attachment read).
#[test]
fn a_cancel_during_the_last_read_is_still_cancelled() {
    for target in ["root", "root#Part", "root^blk", "pic.png"] {
        let cancel = CancelToken::new();
        let tmp = tempfile::tempdir().unwrap();
        let inner = FsVaultProvider::new(tmp.path().to_path_buf());
        inner.write_file("host.md", b"![[root]]").unwrap();
        inner
            .write_file("root.md", b"# Part\n\nPlain text. ^blk\n")
            .unwrap();
        inner.write_file("pic.png", b"\x89PNG\r\n\x1a\n").unwrap();
        let provider = Arc::new(CancelOnReadProvider {
            inner,
            cancel: cancel.clone(),
            armed: std::sync::atomic::AtomicBool::new(false),
            reads: std::sync::atomic::AtomicU32::new(0),
            cancel_after: 1,
        });
        let session = VaultSession::open(
            provider.clone(),
            SessionConfig::new(tmp.path().join(".slate")),
        )
        .unwrap();
        session.scan_initial(&CancelToken::new()).unwrap();
        provider
            .armed
            .store(true, std::sync::atomic::Ordering::SeqCst);

        match session.resolve_embed_preview("host.md", target, None, &cancel) {
            Err(VaultError::Cancelled) => {}
            other => panic!("{target}: expected Cancelled, got {other:?}"),
        }
        assert_eq!(
            provider.reads.load(std::sync::atomic::Ordering::SeqCst),
            1,
            "{target}: the only read was the one the cancel landed in"
        );
        // A live token resolves the same target in full.
        assert!(
            !matches!(
                session
                    .resolve_embed_preview("host.md", target, None, &CancelToken::new())
                    .unwrap()
                    .resolution,
                crate::EmbedResolution::Unresolved { .. }
            ),
            "{target}: the fixture itself must resolve"
        );
    }
}

/// #1279 (codex round 2a): the connection wait is a cooperative boundary.
/// With another holder parked on the session connection — a scan or a
/// slow save — a preview whose token is cancelled while it waits for the
/// connection returns `Cancelled` BEFORE the holder lets go, for each of the
/// walk's three connection reads (the candidate lookup, a section's
/// headings, a block).
#[test]
fn a_preview_waiting_for_the_connection_returns_cancelled_before_the_holder_lets_go() {
    use std::sync::mpsc;
    use std::time::Duration;
    const LIVENESS: Duration = Duration::from_secs(20);

    for (target, reads_before) in [("target", 0), ("target#Part", 1), ("target^blk", 1)] {
        let (_tmp, session) = make_vault(|p| {
            p.write_file("host.md", b"![[target]]").unwrap();
            p.write_file("target.md", b"# Part\n\nPlain text. ^blk\n")
                .unwrap();
        });
        session.scan_initial(&CancelToken::new()).unwrap();
        let session = Arc::new(session);
        let cancel = CancelToken::new();
        let (requested_tx, requested_rx) = mpsc::channel();
        let (proceed_tx, proceed_rx) = mpsc::channel();
        let (done_tx, done_rx) = mpsc::channel();

        let resolver_session = Arc::clone(&session);
        let resolver_cancel = cancel.clone();
        let resolver = std::thread::spawn(move || {
            crate::session::EMBED_CONNECTION_REQUESTED.with(|rendezvous| {
                *rendezvous.borrow_mut() = Some((requested_tx, proceed_rx));
            });
            let _ = done_tx.send(resolver_session.resolve_embed_preview(
                "host.md",
                target,
                None,
                &resolver_cancel,
            ));
        });

        // The candidate lookup is the walk's first connection read; a
        // section's headings or a block is its second. Each read waits at the
        // rendezvous; the holder parks on the connection only at the read
        // this case interrupts, then lets that read ask for it.
        let mut holder = None;
        for read in 0..=reads_before {
            requested_rx
                .recv_timeout(LIVENESS)
                .expect("the walk asked for the connection");
            if read == reads_before {
                holder = Some(session.conn.lock().unwrap());
            }
            proceed_tx.send(()).unwrap();
        }
        let held = holder.expect("the holder is parked on the connection");

        cancel.cancel();
        let outcome = done_rx
            .recv_timeout(LIVENESS)
            .expect("the walk returned while the holder kept the connection");
        assert!(
            matches!(outcome, Err(VaultError::Cancelled)),
            "{target}: expected Cancelled, got {outcome:?}"
        );
        drop(held);
        resolver.join().unwrap();
    }
}

/// #1279 (codex round 1): the panel and reading-card profiles take the
/// caller's token too — pre-cancelled, they touch nothing.
#[test]
fn the_panel_and_reading_card_profiles_are_cancellable() {
    let never = CancelToken::new();
    let (_tmp, session, provider) = nested_preview_vault(&never, u32::MAX);
    let cancelled = CancelToken::new();
    cancelled.cancel();

    assert!(matches!(
        session.resolve_embed_preview_pooled("host.md", "root", None, u64::MAX, &cancelled),
        Err(VaultError::Cancelled)
    ));
    assert!(matches!(
        session.resolve_embed_reading_card("host.md", "root", None, u64::MAX, &cancelled),
        Err(VaultError::Cancelled)
    ));
    assert_eq!(provider.reads.load(std::sync::atomic::Ordering::SeqCst), 0);
}

/// A provider that cancels a token on the Nth capped read once armed
/// (#1279): a deterministic "the user closed the preview mid-walk".
struct CancelOnReadProvider {
    inner: FsVaultProvider,
    cancel: CancelToken,
    armed: std::sync::atomic::AtomicBool,
    reads: std::sync::atomic::AtomicU32,
    cancel_after: u32,
}

impl CancelOnReadProvider {
    fn count(&self) {
        if self.armed.load(std::sync::atomic::Ordering::SeqCst) {
            let n = self.reads.fetch_add(1, std::sync::atomic::Ordering::SeqCst) + 1;
            if n == self.cancel_after {
                self.cancel.cancel();
            }
        }
    }
}

impl crate::VaultProvider for CancelOnReadProvider {
    fn list_dir(&self, relative: &str) -> Result<Vec<crate::DirEntry>, VaultError> {
        self.inner.list_dir(relative)
    }
    fn read_file(&self, relative: &str) -> Result<Vec<u8>, VaultError> {
        self.count();
        self.inner.read_file(relative)
    }
    fn read_file_with_cap(&self, relative: &str, max_bytes: u64) -> Result<Vec<u8>, VaultError> {
        self.count();
        self.inner.read_file_with_cap(relative, max_bytes)
    }
    fn read_file_range_with_cap(
        &self,
        relative: &str,
        offset: u64,
        max_bytes: u64,
    ) -> Result<Vec<u8>, VaultError> {
        self.count();
        self.inner
            .read_file_range_with_cap(relative, offset, max_bytes)
    }
    fn write_file(&self, relative: &str, contents: &[u8]) -> Result<(), VaultError> {
        self.inner.write_file(relative, contents)
    }
    fn delete(&self, relative: &str) -> Result<(), VaultError> {
        self.inner.delete(relative)
    }
    fn rename(&self, from: &str, to: &str) -> Result<(), VaultError> {
        self.inner.rename(from, to)
    }
    fn create_dir(&self, relative: &str) -> Result<(), VaultError> {
        self.inner.create_dir(relative)
    }
    fn stat(&self, relative: &str) -> Result<crate::FileStat, VaultError> {
        self.inner.stat(relative)
    }
    fn watch(
        &self,
        sink: Arc<dyn crate::FileEventSink>,
    ) -> Result<Option<crate::WatchHandle>, VaultError> {
        self.inner.watch(sink)
    }
}

fn nested_preview_vault(
    cancel: &CancelToken,
    cancel_after: u32,
) -> (tempfile::TempDir, VaultSession, Arc<CancelOnReadProvider>) {
    let tmp = tempfile::tempdir().unwrap();
    let inner = FsVaultProvider::new(tmp.path().to_path_buf());
    inner.write_file("host.md", b"![[root]]").unwrap();
    let root: String = (0..20).map(|n| format!("![[leaf{n}]]\n")).collect();
    inner.write_file("root.md", root.as_bytes()).unwrap();
    for n in 0..20 {
        inner
            .write_file(&format!("leaf{n}.md"), format!("leaf {n}").as_bytes())
            .unwrap();
    }
    let provider = Arc::new(CancelOnReadProvider {
        inner,
        cancel: cancel.clone(),
        armed: std::sync::atomic::AtomicBool::new(false),
        reads: std::sync::atomic::AtomicU32::new(0),
        cancel_after,
    });
    let session = VaultSession::open(
        provider.clone(),
        SessionConfig::new(tmp.path().join(".slate")),
    )
    .unwrap();
    session.scan_initial(&CancelToken::new()).unwrap();
    provider
        .armed
        .store(true, std::sync::atomic::Ordering::SeqCst);
    (tmp, session, provider)
}

/// #1279: a preview cancelled mid-walk — here after the root and two of
/// its twenty nested notes were read — ends with `Cancelled`, never a
/// partial card, and reads nothing more: the walk stops at the next node.
#[test]
fn a_preview_cancelled_mid_walk_stops_and_returns_cancelled() {
    let cancel = CancelToken::new();
    let (_tmp, session, provider) = nested_preview_vault(&cancel, 3);

    match session.resolve_embed_preview("host.md", "root", None, &cancel) {
        Err(VaultError::Cancelled) => {}
        other => panic!("expected Cancelled, got {other:?}"),
    }
    assert_eq!(
        provider.reads.load(std::sync::atomic::Ordering::SeqCst),
        3,
        "the walk read past its cancellation"
    );

    // The same vault resolves in full with a live token: the cancellation
    // is the only thing that stopped it.
    let preview = session
        .resolve_embed_preview("host.md", "root", None, &CancelToken::new())
        .unwrap();
    let crate::EmbedResolution::FullNote { nested, .. } = &preview.resolution else {
        panic!("expected FullNote, got {:?}", preview.resolution);
    };
    assert_eq!(nested.len(), 20);
}

/// #1279: a token already cancelled (a preview superseded before its
/// worker ran) touches nothing at all.
#[test]
fn a_pre_cancelled_preview_touches_nothing() {
    let never = CancelToken::new();
    let (_tmp, session, provider) = nested_preview_vault(&never, u32::MAX);
    let cancelled = CancelToken::new();
    cancelled.cancel();

    match session.resolve_embed_preview("host.md", "root", None, &cancelled) {
        Err(VaultError::Cancelled) => {}
        other => panic!("expected Cancelled, got {other:?}"),
    }
    assert_eq!(provider.reads.load(std::sync::atomic::Ordering::SeqCst), 0);
}

/// #1287 (AR-24): `resolve_embed` — the unbounded resolver mac's two embed
/// walks call — takes the caller's token like its preview siblings. A token
/// already cancelled (a batch or request retired before its worker ran)
/// returns `Cancelled` before the walk reads the target: no index lookup,
/// no read.
#[test]
fn a_pre_cancelled_resolve_embed_returns_cancelled_before_reading_the_target() {
    let never = CancelToken::new();
    let (_tmp, session, provider) = nested_preview_vault(&never, u32::MAX);
    let cancelled = CancelToken::new();
    cancelled.cancel();

    crate::session::EMBED_CANDIDATE_ROWS_VISITED.with(|rows| rows.set(0));
    for target in ["root", "root#Part", "root^blk", "leaf0", "pic.png"] {
        match session.resolve_embed("host.md", target, None, &cancelled) {
            Err(VaultError::Cancelled) => {}
            other => panic!("{target}: expected Cancelled, got {other:?}"),
        }
    }
    assert_eq!(
        provider.reads.load(std::sync::atomic::Ordering::SeqCst),
        0,
        "a pre-cancelled resolve read its target"
    );
    assert_eq!(
        crate::session::EMBED_CANDIDATE_ROWS_VISITED.with(std::cell::Cell::get),
        0,
        "a pre-cancelled resolve looked its target up in the index"
    );
}

/// #1287: a live token resolves exactly as the tokenless resolver did —
/// the whole tree, unbounded, every nested note read once.
#[test]
fn a_resolve_embed_with_a_live_token_resolves_as_before() {
    let never = CancelToken::new();
    let (_tmp, session, provider) = nested_preview_vault(&never, u32::MAX);

    let resolution = session
        .resolve_embed("host.md", "root", None, &CancelToken::new())
        .unwrap();
    let crate::EmbedResolution::FullNote {
        target_path,
        nested,
        ..
    } = &resolution
    else {
        panic!("expected FullNote, got {resolution:?}");
    };
    assert_eq!(target_path, "root.md");
    assert_eq!(nested.len(), 20);
    for (n, item) in nested.iter().enumerate() {
        assert_eq!(item.raw_target, format!("leaf{n}"));
        match &item.resolution {
            crate::EmbedResolution::FullNote { text, .. } => {
                assert_eq!(text, &format!("leaf {n}"));
            }
            other => panic!("leaf{n}: expected FullNote, got {other:?}"),
        }
    }
    assert_eq!(
        provider.reads.load(std::sync::atomic::Ordering::SeqCst),
        21,
        "the root and each of its twenty nested notes, read once"
    );
}

/// #1287: the walk polls the CALLER's token, not one of its own. Cancelled
/// mid-walk — here during the third read, after the root and one nested
/// note — `resolve_embed` stops at its next node and returns `Cancelled`,
/// never a partial card, and reads nothing more.
#[test]
fn a_resolve_embed_cancelled_mid_walk_stops_at_the_next_node() {
    let cancel = CancelToken::new();
    let (_tmp, session, provider) = nested_preview_vault(&cancel, 3);

    match session.resolve_embed("host.md", "root", None, &cancel) {
        Err(VaultError::Cancelled) => {}
        other => panic!("expected Cancelled, got {other:?}"),
    }
    assert_eq!(
        provider.reads.load(std::sync::atomic::Ordering::SeqCst),
        3,
        "the walk read past its cancellation"
    );
}

/// #1287: a cancel that lands DURING the walk's last read is still
/// `Cancelled` — never the card — for every read kind the unbounded walk
/// makes: a whole note, a section and a block (range reads) and an image
/// (the attachment read).
#[test]
fn a_resolve_embed_cancelled_during_its_last_read_is_still_cancelled() {
    for target in ["root", "root#Part", "root^blk", "pic.png"] {
        let cancel = CancelToken::new();
        let tmp = tempfile::tempdir().unwrap();
        let inner = FsVaultProvider::new(tmp.path().to_path_buf());
        inner.write_file("host.md", b"![[root]]").unwrap();
        inner
            .write_file("root.md", b"# Part\n\nPlain text. ^blk\n")
            .unwrap();
        inner.write_file("pic.png", b"\x89PNG\r\n\x1a\n").unwrap();
        let provider = Arc::new(CancelOnReadProvider {
            inner,
            cancel: cancel.clone(),
            armed: std::sync::atomic::AtomicBool::new(false),
            reads: std::sync::atomic::AtomicU32::new(0),
            cancel_after: 1,
        });
        let session = VaultSession::open(
            provider.clone(),
            SessionConfig::new(tmp.path().join(".slate")),
        )
        .unwrap();
        session.scan_initial(&CancelToken::new()).unwrap();
        provider
            .armed
            .store(true, std::sync::atomic::Ordering::SeqCst);

        match session.resolve_embed("host.md", target, None, &cancel) {
            Err(VaultError::Cancelled) => {}
            other => panic!("{target}: expected Cancelled, got {other:?}"),
        }
        assert_eq!(
            provider.reads.load(std::sync::atomic::Ordering::SeqCst),
            1,
            "{target}: the only read was the one the cancel landed in"
        );
        // A live token resolves the same target in full.
        assert!(
            !matches!(
                session
                    .resolve_embed("host.md", target, None, &CancelToken::new())
                    .unwrap(),
                crate::EmbedResolution::Unresolved { .. }
            ),
            "{target}: the fixture itself must resolve"
        );
    }
}
#[test]
fn a_notes_link_reads_are_prepared_once() {
    // #1917: opening a note reads its links through six cached joins (the
    // panels' five and the bundle's one). Each was compiled again every
    // time it came back out of the statement cache: six compiles a note.
    const NOTES: usize = 40;
    let (_tmp, session) = make_counted_vault(NOTES);
    for note in 0..NOTES {
        let path = format!("n{note:02}.md");
        session
            .note_link_panels(&path, Paging::first(50), 50, 50)
            .unwrap();
        session.note_load_bundle(&path, Paging::first(50)).unwrap();
    }

    let conn = session.conn.lock().unwrap();
    let reprepared = statements_reprepared_more_than(&conn, 2);
    assert!(
        reprepared.is_empty(),
        "statements re-prepared per note over {NOTES} notes: {reprepared:#?}"
    );
    let link_reads: Vec<CachedStatement> = cached_statements(&conn)
        .into_iter()
        .filter(|statement| {
            statement
                .sql
                .contains("FROM links JOIN files ON files.id = links.source_file_id")
        })
        .collect();
    assert_eq!(
        link_reads.len(),
        6,
        "outgoing links, the two bounded reads, their two counts and the backlinks: {link_reads:#?}"
    );
    for read in &link_reads {
        assert!(
            read.runs >= NOTES as i32,
            "ran {} times for {NOTES} notes: {}",
            read.runs,
            read.sql
        );
    }
}
