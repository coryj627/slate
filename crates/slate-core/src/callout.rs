// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Obsidian callouts (plan 47 CB-26, #1775, CD17).
//!
//! A callout is a block quote whose first line opens with a marker:
//! `> [!type]`, an optional `+` (folds, starts open) or `-` (folds, starts
//! closed) right after it, then an optional title to the end of the line.
//! pulldown-cmark's GFM blockquote tags know five types, require the tag to
//! end the line and take no title or fold marker, so core parses the marker
//! itself and leaves `ENABLE_GFM` off ([`crate::reading`]).
//!
//! Core owns every word a reader hears about a callout ([`callout_words`]),
//! so no host composes a fragment (AGENTS.md: accessible output is produced
//! in core). The reading walk splits a callout's title line into its own
//! [`crate::reading::ReadingBlockKind::Callout`] block.

/// Obsidian's callout kinds, with their aliases folded in, for host styling.
/// Speech uses the type as written, not this kind (the owner's answer 1).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum CalloutKind {
    Note,
    Abstract,
    Info,
    Todo,
    Tip,
    Success,
    Question,
    Warning,
    Failure,
    Danger,
    Bug,
    Example,
    Quote,
    /// Any type Obsidian does not name, which Obsidian styles as a note.
    Custom,
}

/// Whether a callout folds, and how it starts.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum CalloutFold {
    /// No fold marker: the callout does not fold.
    None,
    /// `+`: folds, starts open.
    Expanded,
    /// `-`: folds, starts closed.
    Collapsed,
}

/// One parsed callout marker line.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct CalloutMarker {
    /// The type as written, with any trailing spaces inside the brackets
    /// trimmed (`WARNING`, `faq`, `my-type`).
    pub type_name: String,
    pub kind: CalloutKind,
    pub fold: CalloutFold,
    /// The authored title, Markdown kept, trimmed; `None` when the line
    /// holds nothing after the marker.
    pub title: Option<String>,
}

/// The marker line of a callout's title block: its first line, without its
/// line ending (`\n` or `\r\n`) and without its quote chrome. The parser, the
/// title and a host's fold key all read this one line, so a separator `>`
/// line or a CR after the title never reaches them (the red team's R5).
pub fn callout_marker_line(source: &str) -> &str {
    let line = source.split('\n').next().unwrap_or(source);
    let mut line = line.strip_suffix('\r').unwrap_or(line);
    loop {
        let lead = line.trim_start_matches([' ', '\t']);
        match lead.strip_prefix('>') {
            Some(rest) => line = rest,
            None => return lead,
        }
    }
}

/// Parse a marker line (after the quote chrome): `[!`, a type that starts
/// right after it and holds no `]` (Obsidian's metadata after a `|` is not
/// part of it), `]`, an optional `+` or `-` directly
/// after, then optional spaces and a title to the end of the line. Anything
/// else is not a marker. A trailing `\r`, tabs and trailing spaces are
/// tolerated.
pub fn parse_callout_marker(line: &str) -> Option<CalloutMarker> {
    let line = line.strip_suffix('\r').unwrap_or(line);
    let rest = line.trim_start_matches([' ', '\t']).strip_prefix("[!")?;
    let close = rest.find(']')?;
    let written = &rest[..close];
    // Obsidian's help writes the type right after `[!`; one that starts
    // with a space is not a marker (`[! note]`).
    if written.is_empty() || written.starts_with(char::is_whitespace) {
        return None;
    }
    // Obsidian's callout metadata follows a `|` (`[!infobox|left]`); the
    // type is what stands before it.
    let type_name = written.split('|').next().unwrap_or(written).trim_end();
    if type_name.is_empty() {
        return None;
    }
    let after = &rest[close + 1..];
    let (fold, after) = if let Some(after) = after.strip_prefix('+') {
        (CalloutFold::Expanded, after)
    } else if let Some(after) = after.strip_prefix('-') {
        (CalloutFold::Collapsed, after)
    } else {
        (CalloutFold::None, after)
    };
    let title = after.trim_matches([' ', '\t', '\r']);
    Some(CalloutMarker {
        type_name: type_name.to_owned(),
        kind: callout_kind(type_name),
        fold,
        title: (!title.is_empty()).then(|| title.to_owned()),
    })
}

/// The kind a type names, case-insensitively, with Obsidian's aliases.
pub fn callout_kind(type_name: &str) -> CalloutKind {
    match type_name.to_lowercase().as_str() {
        "note" => CalloutKind::Note,
        "abstract" | "summary" | "tldr" => CalloutKind::Abstract,
        "info" => CalloutKind::Info,
        "todo" => CalloutKind::Todo,
        "tip" | "hint" | "important" => CalloutKind::Tip,
        "success" | "check" | "done" => CalloutKind::Success,
        "question" | "help" | "faq" => CalloutKind::Question,
        "warning" | "caution" | "attention" => CalloutKind::Warning,
        "failure" | "fail" | "missing" => CalloutKind::Failure,
        "danger" | "error" => CalloutKind::Danger,
        "bug" => CalloutKind::Bug,
        "example" => CalloutKind::Example,
        "quote" | "cite" => CalloutKind::Quote,
        _ => CalloutKind::Custom,
    }
}

/// The title a callout with no authored title shows: the type as written,
/// in title case (`faq` gives "Faq", `WARNING` gives "Warning"), as Obsidian
/// shows it.
pub fn callout_default_title(type_name: &str) -> String {
    let mut chars = type_name.chars();
    match chars.next() {
        Some(first) => first.to_uppercase().collect::<String>() + &chars.as_str().to_lowercase(),
        None => String::new(),
    }
}

/// One part of a callout's title line, in the order a reader meets it.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CalloutLinePart {
    /// The type word, shown before an authored title ("Warning").
    VisibleType { text: String },
    /// Words a screen reader reads and the screen does not show.
    Hidden { text: String },
    /// An element that shows nothing and carries the line's caret height,
    /// right after the hidden words, so a caret never rests beside a hidden
    /// run with nothing after it.
    Spacer,
    /// The visible space between the type word and an authored title.
    Space,
    /// The title's own runs (the type word itself for a default title).
    Title,
    /// The fold arrow, on a callout that folds.
    Arrow,
}

/// Every word a host says about one callout.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct CalloutWords {
    /// The title line's parts, in the order a reader meets them.
    pub line: Vec<CalloutLinePart>,
    /// The type and level, without the title or the state ("Warning
    /// callout", "Note callout, level 2").
    pub role: String,
    /// What a chord landing reads, title first ("Careful, warning callout,
    /// collapsed"; "Note callout" for a default title).
    pub landing: String,
    /// The structural element's name, without the state its pattern
    /// reports ("Warning callout, Careful").
    pub peer_name: String,
    /// The structural element's type ("callout").
    pub peer_type: String,
}

/// The words for one callout. `title_plain` is the title's plain text (the
/// title segment's content); `level` is 1 for a callout that is not inside
/// another; `folded` is `None` for a callout that does not fold, else whether
/// it is folded now. Type first on the title line (the owner's answer 1),
/// title first on a landing (the lead's ruling of 2026-11-28).
pub fn callout_words(
    type_name: &str,
    title_plain: &str,
    title_is_default: bool,
    level: u8,
    folded: Option<bool>,
) -> CalloutWords {
    let shown = callout_default_title(type_name);
    let level_words = if level >= 2 {
        format!(", level {level}")
    } else {
        String::new()
    };
    let state = folded.map(|folded| if folded { "collapsed" } else { "expanded" });
    let role = format!("{shown} callout{level_words}");
    let title = title_plain.trim();
    let fold_arrow = folded.map(|_| CalloutLinePart::Arrow);
    let (line, landing, peer_name) = if title_is_default {
        let state_words = state.map(|state| format!(", {state}")).unwrap_or_default();
        let line = [
            CalloutLinePart::Title,
            CalloutLinePart::Hidden {
                text: format!(" callout{level_words}{state_words}"),
            },
            CalloutLinePart::Spacer,
        ]
        .into_iter()
        .chain(fold_arrow)
        .collect();
        (line, format!("{role}{state_words}"), role.clone())
    } else {
        let state_words = state.map(|state| format!(", {state}")).unwrap_or_default();
        let line = [
            CalloutLinePart::VisibleType {
                text: shown.clone(),
            },
            CalloutLinePart::Hidden {
                text: format!(" callout{level_words}{state_words}, "),
            },
            CalloutLinePart::Spacer,
            CalloutLinePart::Space,
            CalloutLinePart::Title,
        ]
        .into_iter()
        .chain(fold_arrow)
        .collect();
        let landing = format!(
            "{title}, {} callout{level_words}{state_words}",
            shown.to_lowercase()
        );
        (line, landing, format!("{role}, {title}"))
    };
    CalloutWords {
        line,
        role,
        landing,
        peer_name,
        peer_type: "callout".to_owned(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn marker(
        type_name: &str,
        kind: CalloutKind,
        fold: CalloutFold,
        title: Option<&str>,
    ) -> Option<CalloutMarker> {
        Some(CalloutMarker {
            type_name: type_name.to_owned(),
            kind,
            fold,
            title: title.map(str::to_owned),
        })
    }

    #[test]
    fn a_marker_reads_its_type_fold_and_title() {
        use CalloutFold as F;
        use CalloutKind as K;
        let cases = [
            ("[!note]", marker("note", K::Note, F::None, None)),
            (
                "[!tip] Title",
                marker("tip", K::Tip, F::None, Some("Title")),
            ),
            (
                "[!faq]+ Q",
                marker("faq", K::Question, F::Expanded, Some("Q")),
            ),
            (
                "[!warning]-",
                marker("warning", K::Warning, F::Collapsed, None),
            ),
            (
                "[!warning]- Careful",
                marker("warning", K::Warning, F::Collapsed, Some("Careful")),
            ),
            (
                "[!custom] Anything",
                marker("custom", K::Custom, F::None, Some("Anything")),
            ),
            (
                "[!WARNING] x",
                marker("WARNING", K::Warning, F::None, Some("x")),
            ),
            ("[!Note] y", marker("Note", K::Note, F::None, Some("y"))),
            (
                "[!tip] A **bold** title and a [[link]]",
                marker(
                    "tip",
                    K::Tip,
                    F::None,
                    Some("A **bold** title and a [[link]]"),
                ),
            ),
            (
                "[!note] Title\r",
                marker("note", K::Note, F::None, Some("Title")),
            ),
            (
                "[!note]\tTabbed",
                marker("note", K::Note, F::None, Some("Tabbed")),
            ),
            (
                "[!note] Spaced   ",
                marker("note", K::Note, F::None, Some("Spaced")),
            ),
            ("[!note]   ", marker("note", K::Note, F::None, None)),
            ("[!my-type]", marker("my-type", K::Custom, F::None, None)),
            // Obsidian's callout metadata after a `|` is not the type (the
            // red team's L4).
            (
                "[!infobox|left] Title",
                marker("infobox", K::Custom, F::None, Some("Title")),
            ),
            (
                "[!note|right]- Folded",
                marker("note", K::Note, F::Collapsed, Some("Folded")),
            ),
            ("[!|meta]", None),
            // Not markers. A type must start right after `[!`: Obsidian's help
            // writes the marker `[!info]`, with no space (its own parser is
            // not open to read; the form with a space is pinned as text).
            ("[!]", None),
            ("[! ]", None),
            ("[note]", None),
            ("[!note", None),
            ("text [!note]", None),
            ("[! note]", None),
            ("", None),
        ];
        let mut wrong = Vec::new();
        for (line, expected) in cases {
            let got = parse_callout_marker(line);
            if got != expected {
                wrong.push(format!("{line:?}: {got:?}, expected {expected:?}"));
            }
        }
        assert!(wrong.is_empty(), "{}", wrong.join("\n"));
    }

    #[test]
    fn kinds_and_aliases_map_case_insensitively() {
        use CalloutKind as K;
        let table = [
            (K::Note, &["note"][..]),
            (K::Abstract, &["abstract", "summary", "tldr"][..]),
            (K::Info, &["info"][..]),
            (K::Todo, &["todo"][..]),
            (K::Tip, &["tip", "hint", "important"][..]),
            (K::Success, &["success", "check", "done"][..]),
            (K::Question, &["question", "help", "faq"][..]),
            (K::Warning, &["warning", "caution", "attention"][..]),
            (K::Failure, &["failure", "fail", "missing"][..]),
            (K::Danger, &["danger", "error"][..]),
            (K::Bug, &["bug"][..]),
            (K::Example, &["example"][..]),
            (K::Quote, &["quote", "cite"][..]),
        ];
        let mut wrong = Vec::new();
        for (kind, names) in table {
            for name in names {
                for written in [name.to_string(), name.to_uppercase(), {
                    let mut chars = name.chars();
                    let first = chars.next().unwrap().to_uppercase().to_string();
                    first + chars.as_str()
                }] {
                    let got = callout_kind(&written);
                    if got != kind {
                        wrong.push(format!("{written:?}: {got:?}, expected {kind:?}"));
                    }
                }
            }
        }
        for unknown in ["custom", "notes", "my-type", "warn", "x"] {
            if callout_kind(unknown) != K::Custom {
                wrong.push(format!("{unknown:?} must be Custom"));
            }
        }
        assert!(wrong.is_empty(), "{}", wrong.join("\n"));
    }

    #[test]
    fn the_default_title_is_the_type_in_title_case() {
        assert_eq!(callout_default_title("faq"), "Faq");
        assert_eq!(callout_default_title("WARNING"), "Warning");
        assert_eq!(callout_default_title("my-type"), "My-type");
        assert_eq!(callout_default_title("Note"), "Note");
    }

    #[test]
    fn the_words_follow_type_state_title() {
        use CalloutLinePart as P;
        let hidden = |text: &str| P::Hidden {
            text: text.to_owned(),
        };
        let shown = |text: &str| P::VisibleType {
            text: text.to_owned(),
        };

        // An authored title that folds, collapsed: the type word, the hidden
        // words, the spacer right after them, a visible space, the title,
        // and the arrow last (the owner's answers 1 and 8).
        let words = callout_words("warning", "Careful", false, 1, Some(true));
        assert_eq!(
            words.line,
            vec![
                shown("Warning"),
                hidden(" callout, collapsed, "),
                P::Spacer,
                P::Space,
                P::Title,
                P::Arrow,
            ]
        );
        assert_eq!(words.landing, "Careful, warning callout, collapsed");
        assert_eq!(words.peer_name, "Warning callout, Careful");
        assert_eq!(words.role, "Warning callout");
        assert_eq!(words.peer_type, "callout");

        // Expanded.
        let words = callout_words("faq", "Questions", false, 1, Some(false));
        assert_eq!(
            words.line,
            vec![
                shown("Faq"),
                hidden(" callout, expanded, "),
                P::Spacer,
                P::Space,
                P::Title,
                P::Arrow,
            ]
        );
        assert_eq!(words.landing, "Questions, faq callout, expanded");
        assert_eq!(words.peer_name, "Faq callout, Questions");

        // An authored title that does not fold: no state and no arrow.
        let words = callout_words("tip", "My title", false, 1, None);
        assert_eq!(
            words.line,
            vec![
                shown("Tip"),
                hidden(" callout, "),
                P::Spacer,
                P::Space,
                P::Title
            ]
        );
        assert_eq!(words.landing, "My title, tip callout");
        assert_eq!(words.peer_name, "Tip callout, My title");

        // A default title: the title is the type word itself, so the hidden
        // words follow it, then the spacer, then the arrow if it folds.
        let words = callout_words("note", "Note", true, 1, None);
        assert_eq!(words.line, vec![P::Title, hidden(" callout"), P::Spacer]);
        assert_eq!(words.landing, "Note callout");
        assert_eq!(words.peer_name, "Note callout");
        assert_eq!(words.role, "Note callout");

        let words = callout_words("WARNING", "Warning", true, 1, Some(true));
        assert_eq!(
            words.line,
            vec![P::Title, hidden(" callout, collapsed"), P::Spacer, P::Arrow]
        );
        assert_eq!(words.landing, "Warning callout, collapsed");

        // A callout inside a callout says its level after the type.
        let words = callout_words("note", "Inner", false, 2, Some(false));
        assert_eq!(
            words.line,
            vec![
                shown("Note"),
                hidden(" callout, level 2, expanded, "),
                P::Spacer,
                P::Space,
                P::Title,
                P::Arrow,
            ]
        );
        assert_eq!(words.landing, "Inner, note callout, level 2, expanded");
        assert_eq!(words.peer_name, "Note callout, level 2, Inner");
        assert_eq!(words.role, "Note callout, level 2");

        let words = callout_words("note", "Note", true, 2, None);
        assert_eq!(
            words.line,
            vec![P::Title, hidden(" callout, level 2"), P::Spacer]
        );
    }

    #[test]
    fn the_marker_line_drops_its_chrome_and_line_ending() {
        assert_eq!(
            callout_marker_line("> [!note] Title\n>\n> Body"),
            "[!note] Title"
        );
        assert_eq!(
            callout_marker_line("> [!note] Title\r\n> Body"),
            "[!note] Title"
        );
        assert_eq!(callout_marker_line("> > [!note]- Inner"), "[!note]- Inner");
        assert_eq!(callout_marker_line(">[!tip]"), "[!tip]");
    }
}
