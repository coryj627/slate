# CB-26: a callout is an element a reader can move to and fold

Issues: Closes #1775. Size L. Lanes: rust, windows, swift (compile only, by blind mirror edits). AT: a full NVDA pass and a Narrator pass, base and head (owed by the row). Wave: C15, slot 2, the wave's FFI slot. Decision: CD17, the owner's answer of 2026-11-16 ("a structured callout over the FFI, with foldable callouts, in this plan"), and the owner's answers of 2026-11-28 to the design's eight choices, each as recommended (§"The owner's answers"). Review: an Opus xhigh red team on this spec and on the diff, then Codex adversarial-review rounds until it approves, then the lead's merge judge. One PR (the lead's ruling L4, 2026-11-28).

Plan row, verbatim: "A callout is an element with its type and title over the FFI, and on Windows a reader can move to it and fold or unfold it; it opens with a short design the owner reads (the plan lead's call, 2026-11-16)".

Every `path:line` is as of `main` at ca5e04f3, read on 2026-11-28. `C/` is `crates/slate-core/src/`, `U/` is `crates/slate-uniffi/src/`, `S/` is `apps/slate-windows/src/SlateWindows/`, `T/` is `apps/slate-windows/tests/SlateWindows.Tests/`, `G/` is `apps/slate-windows/tests/SlateWindows.AccessibilityTests/`, `M/` is `apps/slate-mac/`. `RDB` is `S/Reading/ReadingDocumentBuilder.cs`, `RS` is `S/Reading/ReadingSurface.cs`, `RCVM` is `S/Reading/ReadingContentViewModel.cs`. The design the owner reads is the principal's `cb26-design.md`; the transcripts, the spike patch and the fixture vault are in the principal's working notes, not committed.

## The lead's rulings (2026-11-28)

- L1: the two quote defects found in step 0 (a lone `>` line between list items in a quote; "blank" read twice at a paragraph break in a quote) are fixed here, as part of the walk CB-26 rewrites, each with a core fact red first, a line under "Found and fixed here", and a mention in CB-26's #1954 line. The goldens and the Swift mirrors are checked for what moves (Design 2).
- L2: NVDA+Up reading the line above after any Down is a comment on #2043 (posted 2026-11-28, comment 7248426185), not CB-26's. CB-26's NVDA pass records it as `main`'s behaviour on base and head.
- L3: four files outside CB-26's §6 row are accepted: `S/WorkspaceViewModel*.cs` (the per-tab fold store; the exact partials go to the lead before any edit), `C/structured_diff.rs`, `apps/slate-windows/tools/ParityHarness/SurfaceSerializer.cs`, and `G/ShellAccessibilityTests.cs` (one callout row in `ReadingTextPattern_RangeFromChildResolvesEveryCustomPeer`). The History diff telling a title edit from a body edit is a behaviour change, with a fact and a PR line (Design 9).
- L4: one PR.
- L5: the fold arrow is a peer-less embedded element right after the hidden words; CB-20's census rule stays; step 0 settles by measurement what a callout that does not fold needs, and a widened rule comes back to the lead with its measurement first.
- The design's own text speaks the title line type first (its section 2) and the chord landing title first (its section 3). This spec says which, after the owner's answer to choice 1 (Design 6).

## The lead's rulings on the spec's calls (2026-11-28)

1. The FFI shape is accepted as proposed.
2. The census: a peer-less spacer with the line's caret height after the hidden words of every callout title; the rule is unchanged.
3. The arrow at the end of the title row, a click folds, its brush and size from the reading theme's tokens; it keeps L5's purpose.
4. The fold store: the new `S/WorkspaceTabViewModel.Callouts.cs` and the clear in `S/WorkspaceViewModel.cs` (`:755-801`) only. (Principal Q's CB-38c, a later chunk, names `WorkspaceViewModel.cs:726-728`; CB-38b does not touch it.)
5. The help text gains "Next callout: Control Alt O. Enter or Space folds one." (Q at the time of this ruling; the owner replaced Q with O on 2026-11-29, Design 6.) It lengthens a line spoken on focus, so it is an owner's-eye item with the before and after sentences quoted. The help text is composed in the host (`S/Commands/NavigationHelp.cs`), not in core; the PR body says so under the architecture rule and keeps the existing pattern, and this chunk does not move it.
6. Copy of a title line carries the visible text only.
7. Invoke on the peer: yes. Narrator's scan mode cannot fold: an owner's-eye item (the lead tells the owner now, since the design said otherwise). The enclosing-element change is not attempted; a line on #1955 records it.
8. `S/Commands/NavigationHelp.cs` is accepted as a §6 exception.
9. F5 (a table inside a quote renders as raw source) is fixed here with F2 and F3, red first, named in the #1954 line. The build stops and tells the lead if the fix leaves `C/reading.rs` and its tests, or changes what a table outside a quote produces.
10. The Milestone W issue for colours and icons is filed with the PR.

F4 (a fold or a task toggle in a note longer than 250 blocks loses the caret) is found and fixed here; the task-toggle half has its own fact, since it is `main`'s defect. The diagram inside a callout has a fact. One PR. The Mac mirror edits are blind, and the PR says so under not delivered and on #1954.

## Step 0, as run

### On `main`, before any change (2026-11-28)

NVDA 2026.3.1 on a copy of the owner's profile (symbol level 200), three sessions; Narrator by Narrator+Ctrl+X; the app launched by `scripts/windows/launch-for-field-pass.ps1 -Root` on a fixture vault (a copy of `demo-vault` plus `Callouts.md`: C1 no title; C2 a title with bold and a wikilink; C3 `+`; C4 `-`; C5 `[!custom]`; C6 title only; C7 two paragraphs and a list; C8 a callout in a callout; C9 a marker on a quote's second line; C10 `[!WARNING]`; C11 `[!Note]`; a plain quote and a heading).

| Case | NVDA, Down onto the line | Narrator |
|---|---|---|
| C1 marker | "[!note]" | "Quote [!note]" |
| C2 marker | "[!tip] C2 title with bold and a ", "link", "Markdown features", " link" | "Quote [!tip] C2 title with bold and a hyperlink, Markdown features link" |
| C3 marker | "[!faq]+ C3 expanded by default" | "Quote [!faq]+ C3 expanded by default" |
| C4 marker, then body | "[!warning]- C4 collapsed by default", then "C4 body, folded by default." (shown and read) | "Quote [!warning]- C4 collapsed by default", then "C4 body, folded by default." |
| C7 | "[!example] C7 two paragraphs and a list", "C7 first paragraph.", "blank", "blank", "C7 second paragraph.", "blank", "blank", "C7 item one", ">", "C7 item two" | "Quote [!example] C7 two paragraphs and a list", "C7 first paragraph.", "blank", the next line early, "•C7 item one", ">", "C7 item two" |
| C9 | "C9 plain quote line.", "[!note] C9 marker on the second line, not a callout" | "Quote C9 plain quote line.", "[!note] C9 marker on the second line, not a callout" |
| plain quote | "A plain block quote, for comparison." (no quote cue) | "Quote A plain block quote, for comparison." |
| heading | "heading level 2", "A level two heading, for comparison" | "heading level 2 A level two heading, for comparison" |

NVDA has no browse mode in the reading view (NVDA+Space says only "NVDA+space"; Q and H do nothing); Tab stops only on the link in C2's title and then leaves the view; Ctrl+Alt+H lands with Slate's notification "A level two heading, for comparison, level 2 heading.". NVDA+Up reads the line above after any Down (L2). The step 0 report holds every phrase.

pulldown-cmark 0.13.6 cannot carry Obsidian callouts: `ENABLE_GFM` knows five types, requires the tag to end the line, and accepts no title and no `+` or `-` (`scanners.rs:227-259`, `firstpass.rs:236-241`), and `READING_PARSE_OPTIONS` (`C/reading.rs:66-68`) feeds table cells and the editor's display-math context too. Core parses the marker itself and leaves `ENABLE_GFM` off.

Narrator on `main` over every callout (C4b, main's own Release output, its `SlateWindows.dll` hash equal to the 18:35 build of ca5e04f3): "Quote [!warning]- C4 collapsed by default", then "C4 body, folded by default." (shown and read); "Quote [!custom] C5 unknown type"; "Quote [!info] C6 title only, no body"; C7's paragraph break read "blank" and then the next line early, and its list read "•C7 item one", ">", "C7 item two"; the nested inner marker read "[!note] C8 inner callout" with no "Quote"; C9 "Quote C9 plain quote line." then "[!note] C9 marker on the second line, not a callout"; "Quote [!WARNING] C10 upper case type"; the plain quote "Quote A plain block quote, for comparison."; the heading "heading level 2 A level two heading, for comparison". Narrator never says "callout".

The parity matrix, run (the lead's ruling): `python3 scripts/generate-parity-matrix.py --check` on ca5e04f3 with the worktree's own `CARGO_TARGET_DIR`, under the build lock, exit 0: "parity matrix verified (193 command rows, 54 with chords; 16 leaves; …)". Design 6 adds `chordSurface` rows only, which the generator does not read, so the build reruns the check and expects the same.

### The spike (2026-11-28, 20:02 to 20:26)

A throwaway Windows-only prototype on ca5e04f3 (`SpikeCallout.cs`: a quote leaf whose first line is a marker becomes a `Section` with a semibold title paragraph and the rest as the body; hidden words by CB-20's `MarkHiddenSpeech`; a "▸"/"▾" `TextBlock` with no automation peer in an `InlineUIContainer` as the arrow; a structural `Group` peer named by its words with `ExpandCollapse`; fold state on the reading model; a fold refreshes through `ApplyBuiltDocument`; Enter after the link arm and Space before the task arm), kept as a patch and reverted, the DLL checked back to main's hash. NVDA 2026.3.1 and Narrator, under the lock.

- **S1, the title line.** Arrangement (b), the owner's answer 8 (visible type, hidden " callout, expanded, ", the arrow, the title): NVDA `'Faq callout, expanded,   C3 expanded by default'`, `'Warning callout, collapsed, … C4 collapsed by default'`; Narrator `Faq callout, expanded, C3 expanded by default`. A callout that does not fold: `'Note callout'`, `'Tip callout, C2 title with bold and a ', 'link', 'Markdown features', ' link'`, `'Custom callout, C5 unknown type'`, `'Info callout, C6 title only, no body'`. The arrow element is silent under both readers (no "graphic", "grouping" or "blank"); the extra spaces in NVDA's strings are the object replacement character, read as a pause. With the title paragraph unmarked, Narrator's "Quote" moves to the body's first line; marked, it reads "Quote Faq callout, …".
- **The census (L5's measurement).** `ReadingEmbeddedElementCensus.EveryHiddenRunIsMarked`, run alone per arrangement with two foldable and two non-folding callouts in its note: a foldable title passes in every arrangement (its hidden words stand before the arrow); a callout that does not fold fails with the same six lines each time, for example `the hidden "Tip callout, " does not stand before the element it speaks for` and `the hidden " callout" does not stand before the element it speaks for`, in the pending, landed and unmatched documents (`spike\census-runs.log`). So a title that does not fold needs an element after its hidden words or a wider rule (Call 2).
- **S2, a fold with no announcement:** after Enter NVDA's own Enter script re-reads part of the line, cut before the title (`'Faq callout, collapsed,  '`); after Space NVDA says nothing; Narrator says nothing after either.
- **S3, the expand-state change on the peer, no announcement (choice 5's evidence):** the `ExpandCollapseState` change, raised on the callout's peer (Slate's log shows it raised) while the keys stay on `ReadingSurface`, was silent under NVDA (its UIA debug log shows no property change handled) and under Narrator.
- **S4, the notification:** "Collapsed." and "Expanded." heard on both readers and both keys; under NVDA with Enter the partial re-read is also sent to speech (+39 ms after the notification), and whether one cuts the other is for the NVDA pass to hear.
- After every fold the caret stayed on the title line; the next Down read the line after the callout when folded and the body when open.
- **S5:** NVDA's object navigation reaches the peer and reads `'Faq callout, expanded, C3 expanded by default', 'grouping', 'expanded'` (the state twice); NVDA+NumpadEnter says "Activate", does not fold, and moves focus out of the reading view to the note's tab. Narrator's scan mode never stops on the peer, and Space, Enter and Narrator+Enter say "Item has no primary action". Spike 2 (below) measured the peer's geometry and an Invoke pattern.
- **S6:** fold state and the caret survived a switch to the editor, a typed character and a switch back.

### Spike 2 (2026-11-28, about 20:30 to 21:00)

The same prototype on arrangement (b) with the notification, kept as `spike2.patch` and reverted (the DLL back to main's `DC5CFF54…` hash).

- **Geometry:** the peer's bounding rectangle is the C3 title line, (1087, 1682) 466 by 44, and its clickable point (1087, 1704) is the line's left edge on the visible "Faq"; neither is inside a tab, and the pointer never moved. So NVDA+NumpadEnter's move to the tab is NVDA's fallback for a peer with no action, not a click.
- **Invoke:** with an `Invoke` pattern on the peer (the same toggle), NVDA+NumpadEnter says "invoke", folds, "Collapsed." is spoken, and the keys stay on `ReadingSurface` (Down read "Line before C4."). Without it: "Activate", no fold, the keys on the tab. Invoke alone made the difference.
- **Narrator's scan mode** still cannot fold, with Invoke on every foldable peer: Space, Enter and Narrator+Enter say "Item has no primary action". The caret's range and its line name `ReadingSurface` (a `Document` with no Invoke) as their enclosing element, so Narrator's scan item is the document. Space folds once scan mode is off.
- **A whole body folds** when every block up to the callout's end goes into its `Section`: a callout with two paragraphs and a list, and an outer `+` callout holding an inner `-` one, fold and unfold whole; the inner keeps its own state through an outer fold; the caret stays on the title; Down after a fold reads the line after the callout.
- **Narrator, Space on C4:** with no announcement only its key echo "Space"; with the notification "Expanded." and "Collapsed.", then Down "Quote C4 body, folded by default." when open and "Line before C5." when folded.

## Drift check

Every claim in `reading/06_reading_view_diagrams.md`'s #1775 section holds at ca5e04f3, except that the FFI records moved by 101 lines (`U/lib.rs:7993-8068` for `ReadingBlockKind` and `ReadingBlock`, `:8339-8362` for `ReadingBlockInlines`) and the fixture runs to `demo-vault/reference/Markdown features.md:22`. The note's "whether the print composer uses this content is unverified" is settled by reading: `M/Sources/SlateMac/Reading/ReadingPrintComposer.swift:147-153` prints the quote's core segment, so the Mac prints the marker too. The note's shape A (the label rewrite) is not what the owner chose.

## Design

### Design 1: core finds a callout and owns its words

A new module `C/callout.rs`:

- `parse_callout_marker(first_line) -> Option<CalloutMarker>`: after the quote chrome, `[!`, a type of one or more characters that are not `]` (trimmed; Obsidian accepts custom types), `]`, an optional `+` or `-` directly after it, then optional spaces and a title to the end of the line. Anything else is not a marker.
- `CalloutKind`: Obsidian's thirteen kinds with their aliases folded in (`note`; `abstract`/`summary`/`tldr`; `info`; `todo`; `tip`/`hint`/`important`; `success`/`check`/`done`; `question`/`help`/`faq`; `warning`/`caution`/`attention`; `failure`/`fail`/`missing`; `danger`/`error`; `bug`; `example`; `quote`/`cite`), case-insensitive, and `Custom` for any other type. Hosts use it for styling later; speech uses the type as written (choice 1).
- `CalloutFold`: `None` (no marker: does not fold), `Expanded` (`+`), `Collapsed` (`-`).
- The default title: the type as written in title case ("faq" gives "Faq"), as Obsidian shows it.
- The words: one pure function, `callout_words(type_name, title_plain, title_is_default, level, folded: Option<bool>) -> CalloutWords`, exported over the FFI so no host composes a fragment (`AGENTS.md`), on the precedent of CB-23's `empty_panel_line`. `CalloutWords` holds: `line`, the title line's parts in the order a reader meets them (`VisibleType(text)`, `Hidden(text)`, `Spacer`, `Space`, `Title`, `Arrow`), for an authored title "Warning" + " callout, collapsed, " + spacer + space + title + arrow and for a default one title + " callout, collapsed" + spacer + arrow (the owner's answers 1 and 8; Design 4); `role`, the type and level without the title or the state ("Warning callout", "Note callout, level 2"), which the Mac's interim row uses as its value (R14); `landing`, title first ("Careful, warning callout, collapsed"; "Note callout" for a default title); `peer_name`, the words without the state ("Warning callout, Careful"); and `peer_type`, "callout". "level 2" joins after the type only for a callout inside a callout.
- `C/dql_inline_fields_db.rs:356-360`'s `> [!` test stays as it is (its question, "is this projection incomplete", is wider than a callout); a comment points at the parser.

### Design 2: the reading walk splits a callout's title line into its own block

In `reading_blocks_source` (`C/reading.rs:153-397`): a quote is fresh from its `Start(Tag::BlockQuote)` until its first leaf. When that first leaf is a paragraph whose first line parses as a marker, the walk pushes a `Callout` cut at the quote's pending container start (so the `>` chrome is covered, as today) and, when the paragraph has more lines, a `BlockQuote` cut at the start of its second line. A stack of open callout cut indices, one per open quote, takes the callout's `end` from that quote's `End(TagEnd::BlockQuote)`; a callout's `level` is the number of open callouts plus one. A marker on a later line of a quote's first paragraph, or in a later paragraph, stays text (Obsidian's rule; C9). The rules, made exact by the red team (R5, R6, R23):

- Only the innermost freshly entered quote can open a callout (`> > [!note]` makes one callout, at quote depth 2); any cut inside a quote, a list item's included, ends its freshness (`> - > [!note]` is not a callout of the outer quote).
- The marker's paragraph must start on the quote's first line: a quote that opens with a blank `>` line and then `> [!note]` is not a callout, as Obsidian's help puts the marker on "the first line of a blockquote" (Obsidian's own behaviour on this shape is not verified here; the rule and its guard pin the choice).
- One helper takes the marker line: the block's first line without its line ending (`\n` or `\r\n`) and without its quote chrome. The parser, the title, `title_is_default` and the fold store's key all read it, so a separator `>` line or a CR after the title never reaches them.

The census that blocks tile the body and cover every non-blank byte holds by construction, since the split only adds a cut. The core census module `C/session/tests/reading.rs` gains a callout generator (with `+`, `-`, a title, nesting, a separator line and CRLF) in its block palette (`:103-114`), and its alignment rule (`expects_segment`, `:458-470`) names `Callout`.

`block_inlines` (`:883-935`) gives a `Callout` block one segment: the title's runs with the marker and fold character stripped (inline markup and links keep their runs), or the default title when there is none.

The two quote defects (L1), fixed in content derivation and not in byte ranges, so the tiling census is untouched:

- F2, as a class (R9): a list item inside a quote keeps quote chrome in its content: the next line's lone `>`, every continuation line's `>` (`> - a\n>   more` reads "a\n>   more"), and, when the list is the quote's first leaf, the item's own `> - ` (`list_item_parts`, `:1012-1061`, returns None on a leading `>` and the item reads its verbatim slice, `:4020-4032`). The walk carries the item's quote depth to the content step, which strips that many `>` markers from every line of the item before the marker split, and drops trailing chrome-only lines with their line endings.
- F3: `quote_content` (`:1063-1083`) keeps the separator `>` line as a trailing empty line of a quote leaf. The content drops trailing lines that are empty after the chrome is stripped, with their line endings (`\r\n` too). Whether NVDA's second "blank" is that line or WPF's paragraph gap is settled by the Windows fact (Facts) and the NVDA pass.

What moves (L1's check, corrected by the red team's R7): F3 changes a committed parity golden, `crates/slate-core/tests/fixtures/parity_golden/editor_semantics.md.json` (`"content":"Quoted text.\n\n"` becomes `"Quoted text."`), which `ParityHarnessCensus.HarnessArtifacts_MatchCommittedGoldensByteForByte` (Windows) and the Mac's `ParityHarnessTests` compare byte for byte, so the goldens are regenerated with the harness and listed; no other parity golden holds F2's or F3's shape (grepped). No markdown fixture holds a callout, so a new `crates/slate-core/tests/fixtures/markdown/callouts.md` puts one through both harnesses, which then compare the `callout` name that Windows' `SurfaceSerializer` and the Mac's `blockKindName` must share. The Mac's `ReadingInlineDifferentialCensus.swift` treats `.callout` as unmapped on both sides (its "mapped" finding fires when only one side maps a block, `:461-469`), and where an asserted document of its corpus holds F2's or F3's shape, a deltas-ledger row is added by blind edit. The Swift corpus mirror (`A11yCorpusCensusTests.swift`) moves with Design 5's event.

### Design 3: the FFI

`U/lib.rs` beside `ReadingBlockKind` (`:7993-8047`):

- `ReadingBlockKind::Callout { kind: CalloutKind, type_name: String, title_is_default: bool, fold: CalloutFold, depth: u8, level: u8, end: u64 }`, where `depth` is the quote depth (for indentation, as `BlockQuote`'s) and `end` is the callout's byte end in whole-source coordinates, so a host takes every following block with `byte_start < end` as the body.
- `CalloutKind` and `CalloutFold` as uniffi enums.
- `callout_words` exported, with `CalloutWords` as a record and its line part as an enum.
- `ReadingNavTarget::Callout` in the target mirror.

The C# bindings are regenerated locally (`generate-bindings.ps1 -Locked`); the Swift bindings are generated by the Mac lane, since no Mac is here (`AGENTS.md`); the generated files are never committed.

### Design 4: Windows renders a callout and folds it

- **The box.** A callout is a `Section` with today's quote bar and padding (`RDB:357-368`'s values), holding its title paragraph and, unless folded, its body: every following block whose `byte_start` is below the callout's `end`, nested callouts as nested `Section`s (spike 2 folded whole bodies this way). Body paragraphs inside a callout keep `MarkQuote` but drop their own bar and padding, so the body does not draw a second bar (R18). The builder gains a current container (the innermost open callout's blocks, else the document's), so a list, code block, diagram or embed card inside a callout is added there. The list stack is cleared whenever the current container changes, on a callout's open and close, across chunks too, so a list after a callout that ends in a list is its own list (R3). An open callout, and the per-projection ordinal counter of the fold keys (R11), carry across a 250-block chunk (`RCVM:42`) the way open lists do, in `ReadingListBuildContext` (`RDB:23-28`).
- **The title line,** in the order core gives (Design 1's parts): for an authored title, the visible type word, the hidden words (" callout, collapsed, "), a spacer, a visible space, the title's runs, then the arrow if it folds; for a default title, the title's runs (the type word itself), the hidden words (" callout, collapsed"), a spacer, then the arrow if it folds. The hidden words use CB-20's `MarkHiddenSpeech` (find skips them, copy leaves them out). The spacer is a peer-less embedded element that shows nothing and carries the line's caret height (`CaretHeightOf`), right after the hidden words, so CB-20's census rule stands unchanged and CB-20's caret rule holds: a caret never rests beside a hidden run with nothing after it, where WPF draws it 0.13 px tall (`RDB:715-741`, `RS:1780-1847`; the red team's R4, which reverses this spec's first recommendation to widen the rule). The arrow is a "▸" or "▾" `TextBlock` with no automation peer in an `InlineUIContainer`, at the end of the title row as the design the owner read says, silent under both readers (S1), its brush and size bound to the reading theme's text tokens (R13); a click on it folds, as Enter does. The visible space between the type word and the title is always there (R22). The title paragraph carries no `MarkQuote`, so Narrator does not say "Quote" before core's words (S1); the body's first line then gets Narrator's "Quote". A new `ReadingSemantics.MarkCalloutTitle` marks the title paragraph for the peer and the keys.
- **Fold state.** A per-tab store (Files) keyed by the callout's marker line (Design 2's helper) and its ordinal among callouts with that same line in the whole projection, so an edit elsewhere, a callout added above another with a different line, or a save keeps each callout's state; a title edit makes a new key, which starts at its authored default. A key absent from the store means the authored default (`-` folded, `+` open). The store is the one source of truth (R10): a toggle reads and writes it at once, so two quick presses fold and unfold rather than both computing the same new state, and the peer reports its state from it. The store lives on the tab, so a rescan reload, which replaces the tab's reading model (`S/WorkspaceViewModel.cs:699-785`), keeps it; a mode switch and a tab switch keep the model and so the store; an in-place navigation to another note clears it, and so does following a link away and back (R24, on the owner's-eye list); reopening the note starts a new tab with an empty store (the owner's answer 7).
- **The rebuild.** A fold rebuilds the document from the published blocks, not by fetching the blocks again, through the republish path (`RS.ApplyBuiltDocument`, `:728-812`) (R10). The caret anchor (top-level block, offset in it) is not resolved against a partial document: when the anchored block is in a chunk not yet appended, the surface keeps the anchor and applies it in `Model_BlocksAppended` (`RS:393-406`) when that chunk arrives (R1, a blocker: today `PositionAt` returns the content end, `RS:872-881`, and the caret is lost). The same defect moves the caret after a task toggle in a note longer than 250 blocks on `main`; it is fixed with it (Found and fixed here, by its own fact). After a fold or unfold made from the title line, the caret goes to the start of the title line's visible text, so the state words' lengths ("collapsed" is one letter longer than "expanded") never drift it (R12); a fold through the peer that would remove text before or around the caret moves the caret to that callout's title line first.
- **The keys.** Enter at the caret on a foldable title folds or unfolds it, after the link arm (`RS:1362-1464`), so Enter on a link in the title opens it; but the link arm does not take a caret in the title's lead (the type word, the hidden words, the spacer and the space), where it accepts "one symbol before a link" today (`RS:1384-1386`), so a title that starts with a link still folds from its start (R19). Ctrl+Enter on a title does what Enter does, since `TryActivateAtCaret` serves both (R21). Space on a foldable title folds or unfolds it, before the task arm (a title line is never a task line). Each posts Design 5's sentence once. On a title that does not fold, Enter, Ctrl+Enter and Space do what they do today on text: nothing.
- **The peer.** A foldable callout's title paragraph has a structural peer in `ReadingSurfacePeer`'s children (`RS:2418-2443`, beside the heading, list and code peers): control type `Group`; its localized type and name from core (Design 1's words; the name leaves the state out, since the pattern reports it, where the spike's name said it twice); `ExpandCollapse`, whose Expand and Collapse fold; and `Invoke`, which toggles it (spike 2: with Invoke, NVDA's activate folds and the keys stay in the view; without it NVDA moves the keys to the note's tab). Its bounds are the title line's (spike 2). Every route through the peer posts Design 5's sentence. A callout that does not fold has no peer. Narrator's scan mode cannot fold a callout, since its scan item is the document (spike 2); a reader turns scan mode off and uses Space or Enter, and this is on the owner's-eye list (R8).
- **Diagrams inside a callout.** `CompleteDiagrams` finds a pending diagram's paragraph in `Document.Blocks.OfType<Paragraph>()` only (`RS:523`), the top level, and a diagram inside a callout's `Section` would read "Diagram, rendering" for good. It walks `Section`s for pending paragraphs (R2, a blocker); this is a defect in this chunk's feature, since callouts are the first container that nests a diagram.
- **The landmarks.** `CollectLandmarks` (`RDB:2162-2248`) records each built callout title as a `Callout` landmark, with the title bounded as the other landmarks are (`RDB:2276`); a folded callout's body is not built, so the chords skip what it holds (Design 8).

### Design 5: one announcement

`A11yEvent::ReadingCalloutToggled { collapsed: bool }`: "Collapsed." or "Expanded." (choice 5), at Medium, the priority the spike's notification used and both readers spoke (S4; "Citation expanded." is High, but a fold answers the reader's own key with nothing else queued); the top-level count goes from 243 to 244 of uniffi's 256 (`a11y_event_top_level_count_is_pinned`, `C/a11y.rs:10107-10138`). The corpus golden, `tests/fixtures/a11y/corpus.json`, `T/Censuses/A11yCorpusCensus.cs` and `M/Tests/SlateMacTests/A11yCorpusCensusTests.swift` move with it, as CB-20b's did. `ReadingNavTarget::Callout` speaks "callout" in the miss ("No next callout.", `:2908-2911`) and, like `Embed`, takes core's landing text whole in the landing (`:2925-2928`), so the landing does not say "callout" twice.

### Design 6: moving to a callout

Ctrl+Alt+O and Ctrl+Alt+Shift+O (choice 2, as the owner replaced it on 2026-11-29: Ctrl+Alt+Q is taken by another process on the owner's machine, measured by a RegisterHotKey probe and an NVDA pass, the G18 chord-theft class that gave L the alias U and D the alias G) in `ReadingNavigator.Bind` (`S/Reading/ReadingNavigator.cs:61-108`), a `Callout` landmark beside the others (`RDB:2162-2248`, `S/Reading/ReadingLandmark.cs`), two rows in `S/Commands/ChordTable.cs`'s landmark table (`:1653-1680`) and in `chords.json`'s `chordSurface`, and one sentence in the reading view's help text (`S/Commands/NavigationHelp.cs:17-27`, Call 5). A folded callout's body is not in the document, so the chords skip what it holds.

The order of words is deliberately different on arrival and on landing (the owner's answer 1 for arrival; the lead's ruling of 2026-11-28 for the landing, on the owner's-eye list). On arrival by Down or Up the title line reads type first ("Warning callout, collapsed, Careful"), the way NVDA reads a heading line ("heading level 2, Callouts"): the reader is walking the text and meets the structure before its words. On a chord landing it reads title first ("Careful, warning callout, collapsed."), the way every other Ctrl+Alt landing speaks ("A level two heading, for comparison, level 2 heading.", `C/a11y.rs:2912-2931`): the reader asked for "the next callout", so the kind is already known and the title is the news. Both come from core's one `callout_words`, so one change moves either.

### Design 7: the Mac keeps compiling

Blind mirror edits (no Mac here; the Mac lane proves them): a `case .callout` in `ReadingView.swift:422-485`'s `blockView` routed to the quote row with the title segment and core's `role` words ("Warning callout") as the row's accessibility value in place of "block quote, level N", with `folded: None`, so it never says "collapsed" over a body the Mac shows and never repeats the title (R14); the same in `ReadingPrintComposer.swift:129-190`, `M/Tests/SlateMacTests/ParityHarnessTests.swift:1232-1246` (the name the Windows `SurfaceSerializer` gives) and `ReadingViewTests.swift:65-78` with a callout line in its fixture (`:21-55`) and `"callout"` in its kind set (`:109-119`). A Mac user then sees the title on its own quote row with no marker, the body as quote rows, and nothing folds. #1954's existing line is updated with that, F2 and F3.

### Design 8: what a folded body hides from

A folded callout's body is left out of the built document, so the caret, say-all, Select All, Copy, Find (`S/Reading/ReadingTextIndex.cs`) and the landmark chords pass over it without code of their own (choice 6). Folding the outer callout hides an inner one.

### Design 9: the History diff

`C/structured_diff.rs`'s `coarse` (`:99-112`) is exhaustive over block kinds. `Callout` maps to `Paragraph` (decided here, R15): a new coarse kind would need its own noun, the `audio_summary` breakdown and possibly a `DiffOpClass` variant, an FFI change with Mac switches. Because a callout's title line and its first body paragraph are now two blocks, an edit to a callout's title and an edit to its first body line are reported as two paragraph edits at their own lines ("Edited paragraph at line N"), where `main` reports one edit of the quote paragraph that held both (by reading `:661-700`; the fact pins head's output). That is the behaviour change the PR body names.

## Facts

Each is seen red on `main`'s code first (a core fact against the new API is red by failing to compile or by its assertion, as CB-20b's were), unless marked as a guard. Windows facts run under the desktop lock; every wait is on a condition.

Core, `C/callout.rs`:

- `a_marker_reads_its_type_fold_and_title`: a table over `[!note]`, `[!tip] Title`, `[!faq]+ Q`, `[!warning]-`, `[!warning]- Careful`, `[!custom] Anything`, `[!WARNING] x`, `[!Note] y`, a title with `**bold**` and `[[link]]`, the marker line with a trailing `\r`, a tab, and trailing spaces; and the non-markers `[!]`, `[note]`, `[!note`, `text [!note]`, and `[! note]` as Obsidian treats it (the build reads Obsidian's rule and pins it).
- `kinds_and_aliases_map_case_insensitively`: each of the thirteen kinds and every alias; `Custom` for an unknown type.
- `the_default_title_is_the_type_in_title_case`: `faq` gives "Faq", `WARNING` gives "Warning", `my-type` gives "My-type".
- `the_words_follow_type_state_title`: `callout_words` for each fold state, a default and an authored title, level 1 and 2: the line's parts and their order (the owner's answers 1 and 8; the spacer after the hidden words; the arrow last), the landing title first (the lead's ruling), the peer's name without the state, `role`, and the type "callout".

Core, `C/reading.rs` (beside the quote facts at `:2621`):

- `a_callouts_title_line_is_its_own_block`: `> [!warning]- Careful\n> Body.` gives a `Callout { kind: Warning, type_name: "warning", title_is_default: false, fold: Collapsed, depth: 1, level: 1, end }` block over the first line and a `BlockQuote { depth: 1 }` over the second; the title segment is "Careful" and the body's "Body.". Red on `main`: one `BlockQuote` reading "[!warning]- Careful\nBody.".
- `a_separator_line_and_a_cr_stay_out_of_the_title` (R5): `> [!note] Title\n>\n> Body`, and the same with CRLF, give the title "Title" and the key's marker line `[!note] Title`, with no `\n`, `\r` or `>`.
- `a_title_only_callout_is_one_block`; `a_callouts_end_covers_its_paragraphs_lists_code_and_nested_callouts`; `a_nested_callout_is_level_two_at_quote_depth_two`; `a_callout_inside_a_plain_quote_is_level_one_at_depth_two`; `only_the_innermost_fresh_quote_opens_a_callout` (`> > [!note]`, `> - > [!note]`) (R23); `a_callouts_end_is_right_under_frontmatter`; `a_plain_quote_right_after_a_callout_is_its_own_quote`.
- `a_marker_off_the_quotes_first_line_stays_text` (C9, and `>` then `> [!note]` after a blank quote line, by Design 2's first-line rule): guard, green on `main` (R6).
- `a_titles_runs_keep_their_markup`: bold and a wikilink in the title keep their runs, and the marker and fold character are gone from the content.
- `gfm_blockquote_tags_stay_off`: guard.
- F2 `a_list_item_in_a_quote_carries_no_quote_chrome` (R9), a theory: the next line's lone `>` (red: the content ends "\n>"), a continuation line (red: "a\n>   more"), a list that is the quote's first leaf (red: "> - a"), and the CRLF form of each. F3 `a_quotes_paragraph_break_leaves_no_trailing_empty_line` with LF and CRLF (red: the first leaf's content ends with an empty line, or with "\r").
- `C/session/tests/reading.rs`: the generator's callout shapes in the tiling census (blocks tile the body; every non-blank byte covered) and `Callout` in the alignment rule (R17).

Core, elsewhere: the `U/lib.rs` `From` mirror for `Callout`; `C/a11y.rs`'s corpus golden with `ReadingCalloutToggled` both ways, `ReadingNavNoTarget { Callout }` both directions and `ReadingNavLanded { Callout }`; `a11y_event_top_level_count_is_pinned` at 244; `C/structured_diff.rs` `a_callout_title_edit_and_a_body_edit_are_two_paragraph_edits` (Design 9).

Windows hosted facts, in a new `T/ReadingCalloutTests.cs` unless named:

- `ACalloutsTitleLineReadsTypeStateAndTitle`: for each fixture case, the caret's Line through the surface's Text provider reads core's words and the title, and no `[!` (red on `main`: "[!warning]- C4 collapsed by default").
- `ACaretAtATitlesEndIsDrawnFullHeight` (R4): at the end of an untitled callout's title line, and after the hidden words of an authored one, the caret's drawn height is the line's, not the hidden run's.
- `ACalloutsTitleCarriesNoQuoteStyle`: the title paragraph answers no `StyleId_Quote` and the body's first paragraph does; the body draws one bar, not two (R18).
- `AMinusCalloutOpensFolded` and `APlusCalloutOpensExpanded`.
- `AFoldedBodyIsOutOfTheDocument`: its text is not in the document's range, Find does not match it, Select All and Copy leave it out, and the landmark chords pass over a heading inside it.
- `EnterFoldsAndUnfoldsAFoldableCallout`, `CtrlEnterFoldsAsEnterDoes` and `SpaceFoldsAndUnfoldsAFoldableCallout`: core's sentence is posted once, the caret rests at the title's visible start (R12), and the next Down reads the line after the callout when folded and the first body line when open.
- `TwoQuickPressesFoldAndUnfold` (R10): two presses before the rebuild lands leave the callout as it began, with "Collapsed." then "Expanded.".
- `EnterOnALinkInATitleOpensTheLink`; `EnterAtTheStartOfATitleThatStartsWithALinkFolds` (R19); `EnterOrSpaceOnATitleThatDoesNotFoldDoesNothing` (nothing posted); `AClickOnTheArrowFolds` (R13).
- `FoldingTheOuterCalloutHidesTheInner`, and the inner keeps its own state through an outer fold and unfold (spike 2).
- `FoldStateSurvivesARepublish` (an edit, a save, a rescan reload, a dependency refresh), `FoldStateSurvivesAModeSwitchAndATabSwitch`, `FoldStateResetsWhenTheNoteOpensAgain`, `FoldStateClearsOnAnInPlaceNavigation` (the `AGENTS.md` republish rule; the owner's answer 7), and `ACaretOnATitleSurvivesARepublish`.
- `ACalloutAcrossTheChunkBoundaryKeepsItsBody`: a callout straddling block 250 holds its chunk 2 blocks inside its `Section`, and a fold hides the body in both chunks (R16).
- `AFoldPastBlock250KeepsTheCaretOnTheTitle` (R1), and the find on the way `ATaskTogglePastBlock250KeepsTheCaret` (red on `main`).
- `TwoIdenticalCalloutsInTwoChunksFoldApart` (R11).
- `AListAfterACalloutThatEndsInAListIsItsOwnList` (R3).
- `ADiagramInsideACalloutLands`, open and after an unfold (R2).
- `FoldingAnInnerCalloutThroughItsPeerWithTheCaretAfterItKeepsTheCaret` (R12).
- `TheCalloutChordLandsTitleFirst`, `TheCalloutChordSaysNoNextCallout` both directions, `TheCalloutChordSkipsACalloutInsideAFoldedOne`.
- `TheCalloutPeerFolds`: a foldable callout's peer answers its state from the store, its bounds are the title line's, Expand, Collapse and Invoke fold and post the sentence, the keys stay on the surface, and a peer fold with the caret in the body moves the caret to the title line; a callout that does not fold has no peer.
- `T/Censuses/ReadingEmbeddedElementCensus.cs`: its note holds a callout (`TheCensusNoteHoldsEveryReadingBlockKind` is red once the variant exists), rows for the spacer and the arrow in `EveryEmbeddedElementsLineCarriesItsText`, and their sites in `EveryEmbeddedElementSiteIsInTheCensus` (red until listed); `EveryHiddenRunIsMarked` unchanged and passing on every callout shape.
- `CopyingATitleLineCarriesItsVisibleText` (Call 6): "Warning Careful", with no arrow character and no hidden words.
- `ChordTableTests` (the two rows), `NavigationHelpTests` (Call 5), `A11yCorpusCensus`, `ParityHarnessCensus` over the regenerated goldens and the new `callouts.md` fixture.
- The gate: `G/ShellAccessibilityTests.cs`'s `ReadingTextPattern_RangeFromChildResolvesEveryCustomPeer` gains a callout row (L3).

Mutations, each expected to turn a named fact red: the parser's fold character ignored; aliases unmapped; the split not made; `end` taken from the paragraph instead of the quote; the marker line taken with its line ending; the default title not title-cased; the landing order swapped; the spacer removed; the title paragraph marked as a quote; the folded body built; the fold store dropped on a rescan reload; the toggle reading the built document instead of the store; the ordinal reset per chunk; the list stack not cleared on a callout's close; the diagram search kept at the top level; the anchor resolved against a partial document; the link arm taking a caret in the title's lead; the Enter arm placed before the link arm; Space not bound; Invoke removed; the chord not skipping a folded body; the announcement not posted.

## Files and overlap

- Core: `C/callout.rs` (new), `C/reading.rs`, `C/lib.rs` (the module), `C/a11y.rs`, `C/structured_diff.rs` (L3), `C/session/tests/reading.rs`, `tests/fixtures/a11y/corpus.json`, `crates/slate-core/tests/fixtures/markdown/callouts.md` (new) and the regenerated parity goldens (`crates/slate-core/tests/fixtures/parity_golden/editor_semantics.md.json` and the new fixture's).
- FFI: `U/lib.rs` (§6's `lib.rs` row: "CB-26 (the callout)").
- Windows: `S/Reading/ReadingDocumentBuilder.cs`, `ReadingSurface.cs`, `ReadingSemantics.cs`, `ReadingNavigator.cs`, `ReadingLandmark.cs`, `ReadingContentViewModel.cs`, possibly `ReadingTextIndex.cs` (§6's `Reading/` row); `S/Commands/ChordTable.cs`, `apps/slate-windows/chords.json` (§6's chords row); `S/Commands/NavigationHelp.cs` (not in §6's chords row: Call 8); the per-tab fold store in a new partial `S/WorkspaceTabViewModel.Callouts.cs` and its clear in `S/WorkspaceViewModel.cs` (`:755-801`) (Call 4); `apps/slate-windows/tools/ParityHarness/SurfaceSerializer.cs` (L3).
- Tests: `T/ReadingCalloutTests.cs` (new), `T/Censuses/ReadingEmbeddedElementCensus.cs`, `T/Censuses/A11yCorpusCensus.cs`, `T/ChordTableTests.cs`, `T/NavigationHelpTests.cs`, `G/ShellAccessibilityTests.cs` (one row, L3).
- Mac, blind: `M/Sources/SlateMac/Reading/ReadingView.swift`, `ReadingPrintComposer.swift`, `M/Tests/SlateMacTests/ParityHarnessTests.swift`, `ReadingViewTests.swift`, `A11yCorpusCensusTests.swift`, `ReadingInlineDifferentialCensus.swift`.
- Documents: contract 38's generated ledger (`python scripts/a11y_trigger_ledger.py --write` after the Windows Release build), `a11y_trigger_designations.json`, and the reading rows of the AT navigation map and the W-C matrix where they list the reading chords; the build names each.
- Not touched: `MainWindow*`, `ModalSurfaces.cs`, `EditorInteractions.cs`, contracts 28 and 40, `focus_integrity_manifest.json` (a fold moves no focus), which CB-38b holds; the canvas files, which CB-37 holds. CB-38b's gate journey is a new partial (`ShellAccessibilityTests.EditorPopoverModal.cs`), so the one row in the main partial does not meet it. The parity matrix does not change (the `--check` ran green on `main`; reading chords are `chordSurface` rows the generator does not read, `scripts/generate-parity-matrix.py:434-459`), and the build reruns the check.

## Screen-reader phrases owed

NVDA (full pass) and Narrator, on base (`main`) and head, recorded in the PR. Expected on head, by the owner's answers:

| Case | Down onto the title line | Then |
|---|---|---|
| C1 `> [!note]` | "Note callout" | Down: the body |
| C2 `[!tip]` with a bold and linked title | "Tip callout, C2 title with bold and a, link, Markdown features, link" (NVDA splits the link) | Enter on the link opens it; Enter at the title's start folds nothing (C2 does not fold) |
| C3 `[!faq]+` | "Faq callout, expanded, C3 expanded by default" | Space: "Collapsed."; Down: the line after the callout |
| C4 `[!warning]-` | "Warning callout, collapsed, C4 collapsed by default" | Down: the line after the callout; Enter: NVDA's own partial re-read of the line, then "Expanded."; Down: "C4 body, folded by default." (Narrator: "Quote C4 body, folded by default.") |
| C5 `[!custom]` | "Custom callout, C5 unknown type" | |
| C6 title only | "Info callout, C6 title only, no body" | Down: the next block |
| C7 | "Example callout, C7 two paragraphs and a list" | the body with no "blank" at its paragraph break (none is read outside a quote) and no ">" line (F2, F3) |
| C8 nested | "Question callout, C8 outer callout", then "Note callout, level 2, C8 inner callout" | |
| C9 | unchanged: "C9 plain quote line.", "[!note] C9 marker on the second line, not a callout" | |
| C10, C11 | "Warning callout, C10 upper case type", "Note callout, C11 mixed case type" | |
| Ctrl+Alt+O from the top | "Note callout." for C1, then "C2 title with bold and a Markdown features link, tip callout." | at the end, "No next callout."; Ctrl+Alt+Shift+O backwards |
| NVDA object navigation to C3's callout, NVDA+NumpadEnter | "Faq callout, C3 expanded by default", "grouping", "expanded"; then "invoke" and "Collapsed." | the keys stay in the view |
| Enter or Space on C1's title | nothing | |

Narrator's title line carries no "Quote" prefix, and the body's first line does. Narrator's scan mode cannot fold (spike 2). On both builds NVDA+Up reads the line above after a Down (#2043, L2), and the pass records it as `main`'s behaviour.

## #1954 and #1955

- #1954: the existing "#1775 (CB-26)" line is updated: the Mac's interim (the title on a quote row with "Warning callout" as its value, no marker, nothing folds), F2 and F3's text change on the Mac, and the adoption with folding and a VoiceOver pass owed. Also for that line, by the red team's R26: headings inside a folded callout stay in the Outline panel, which reads the index; when #2034 makes a reading-view landing on an anchor real, it must unfold the callout or stop on its title.
- #1955: (none yet).
- Filed with the PR (the owner's answer 8): an issue for Milestone W, "callouts get a colour and an icon per type", labelled as the repository's other design follow-ups, naming the tokens it needs (one fill and one accent per kind, with contrast rows in each theme) and the design sync that brings them.

## Found on the way

| # | Find | Size | What happens to it |
|---|---|---|---|
| F1 | NVDA+Up reads the line above after any Down in the reading view (step 0, 49 of 49 lines) | High (cause unknown) | Comment on #2043 (L2, posted) |
| F2 | A list item in a quote carries quote chrome (a lone `>` line, continuation lines, a list that is the quote's first leaf) | in the walk CB-26 rewrites | Fixed here (L1; widened to the class by R9) |
| F3 | A paragraph break in a quote reads "blank" twice | in the walk | Fixed here (L1) |
| F4 | A task toggle in a note longer than 250 blocks loses the caret: the anchor is resolved against the first chunk (the red team's R1, by reading) | Small (`RS`, which the PR changes) | Fixed here with the fold's anchor, red first |
| F5 | A table inside a quote renders as raw source with `>` chrome: `reading_table_cells` returns None on the chrome (`C/reading.rs:577-589`, `RDB:1449-1467`); common inside callouts (the red team's R25, by reading) | core, so the Mac sees it too (§4 rule 5) | Call 9 |

## The owner's-eye list (for the PR body)

- The chord landing reads title first ("Careful, warning callout, collapsed.") while the arrival line reads type first ("Warning callout, collapsed, Careful"); the split is deliberate (Design 6) and the owner was not asked.
- Narrator's scan mode cannot fold a callout (its scan item is the document, spike 2); the design said screen readers that browse by element can fold, which holds for NVDA's object navigation (with Invoke) and not for Narrator. A reader turns scan mode off and uses Space or Enter.
- Fold state clears when the tab navigates to another note in place and back (following a link and returning), as well as on reopen and restart.
- The arrow sits at the end of the title row, as the design said; on a title line the type word, the hidden words and a spacer come first.
- Enter just before a title's link opens the link, as before any link (the lead's ruling on R19); every other position on the title line folds with Enter, and Space folds everywhere on it.
- An all-capitals type such as `[!API]` or `[!FAQ]` shows and reads as "Api" or "Faq" (title case, as Obsidian's default title and the owner's answer 1); Codex round 1 asked for "API", declined on the spec.
- The help text spoken on focus grows by one sentence, after the math and diagram sentence and before the Tab sentence, so "either one" still means a formula or a diagram (`NavigationHelp.cs:27`; `NavigationHelpTests.ReadingPeerPublishesTheTableDerivedNavigationEntryPoints` pins the order). Before: "… Next diagram: Control Alt D. Enter speaks either one, Control Shift Enter its source, and Control Enter a formula's braille. Tab moves through links and embedded controls. Enter activates." After: "… Next diagram: Control Alt D. Enter speaks either one, Control Shift Enter its source, and Control Enter a formula's braille. Next callout: Control Alt O. Enter or Space folds one. Tab moves through links and embedded controls. Enter activates."
- A reader's caret survives a rescan reload of the note it is on, on every line (found and fixed here; on `main` it went to the document's start).

## The owner's answers

The owner read the design and answered all eight choices on 2026-11-28, each as recommended (through the lead). Their words:

1. The title line's words: "Type, state, title (Recommended)": "Warning callout, collapsed, Careful"; the type as written; "level 2" only for a callout inside a callout.
2. Moving: "Ctrl+Alt+Q (Recommended)", with Ctrl+Alt+Shift+Q for the previous callout (2026-11-28). Superseded on 2026-11-29, verbatim: "Replace Q with O" (not an alias), after the NVDA head pass found Ctrl+Alt+Q taken by another process on the owner's machine: Ctrl+Alt+O is next callout and Ctrl+Alt+Shift+O previous, and Q is dropped everywhere.
3. Folding: "Enter or Space (Recommended)".
4. Which callouts fold: "Only + or - ones (Recommended)".
5. Fold speech: "\"Collapsed.\" / \"Expanded.\" (Recommended)".
6. What a folded body hides from: "Everything, Find included (Recommended)".
7. Fold memory: "The open tab (Recommended)".
8. Appearance: "Type name, no colours (Recommended)". Colours and icons per type are filed for Milestone W with the PR, labelled as the repository's other design follow-ups.

Not put to the owner: the chord landing's order. By the lead's ruling of 2026-11-28 it stays title first, as the design's section 3 has it, and the split from the arrival line is deliberate (Design 6); it is on the owner's-eye list.

## Calls for the lead

1. **The FFI shape.** `ReadingBlockKind::Callout { kind, type_name, title_is_default, fold, depth, level, end }` with `CalloutKind` and `CalloutFold`, and one `callout_words` returning `CalloutWords { line, landing, peer_name, peer_type, role }` (Designs 1 and 3). Recommended. Cost: one FFI change, the C# bindings here and the Swift ones on the Mac lane, four Swift switches edited blind.
2. **The census rule (L5).** The measurement: a callout that does not fold has no element after its hidden words, and `EveryHiddenRunIsMarked` fails it with six lines (spike `census-runs.log`). The red team's R4 showed the rule also guards CB-20's caret: a caret beside a hidden run with nothing after it is drawn 0.13 px tall. Recommended now: a peer-less spacer after the hidden words of every callout title, carrying the line's caret height, so the rule stays as it is; no widening. This reverses the spec's first recommendation (widen the rule), which did not survive R4.
3. **The arrow's place.** L5 put the arrow right after the hidden words; with the spacer in that place, the arrow can sit at the end of the title row, as the design the owner read says. Recommended: the arrow at the end, a click on it folds, its brush and size bound to the reading theme's text tokens. Cost: none beyond a fact; it departs from L5's wording, not its purpose.
4. **The fold store's partials (L3).** A new partial `S/WorkspaceTabViewModel.Callouts.cs` holds the store, read by the reading model through the tab it already holds (`S/WorkspaceViewModel.cs:400-406` passes `this`), and `S/WorkspaceViewModel.cs`'s in-place navigation (`:755-801`) clears it. No other `WorkspaceViewModel*.cs` partial changes; `WorkspaceViewModel.GraphCreate.cs` (CB-39) is not touched. Recommended.
5. **The reading view's help text** (`S/Commands/NavigationHelp.cs:17-27`, NVDA speaks it on focus): it names the next-heading, link, list, table, math and diagram chords, not embeds or code. Recommended: add "Next callout: Control Alt Q. Enter or Space folds one." (delivered as "Control Alt O" after the owner's answer of 2026-11-29); cost: a longer focus help and a `NavigationHelpTests` row. Alternative: leave it out, as for embeds and code.
6. **Copy of a title line** carries its visible text with the arrow and the hidden words left out ("Warning Careful"). Recommended; the Markdown source would depart from "copy what is shown" (the owner's answer 6).
7. **Invoke on the peer.** Recommended: yes (spike 2: NVDA's activate then folds and keeps the keys in the view). Narrator's scan mode still cannot fold; making a title-line range name the callout's peer as its enclosing element (`HeadingStyleText`) might let it, untested. Recommended: record it on the owner's-eye list and do not attempt it here, since it changes what every client reads as the title line's element.
8. **`S/Commands/NavigationHelp.cs`** is outside §6's chords row. Recommended: accept it as a §6 exception for Call 5.
9. **F5, a table inside a quote** renders as raw source with `>` chrome, in core, so the Mac sees it too. Recommended: fix it here with F2 and F3, as part of the walk (a callout's body is where readers will meet it), with a core fact red first and a mention in the #1954 line, as L1 ruled for the two quote defects. Alternative: a #1955 line under §4 rule 5.
10. **The Milestone W issue** for colours and icons per type (the owner's answer 8) is filed with the PR. Recommended.

## What delivery changed

Delivered on `claude/plan-47-cb26-callouts` at f8ecc3b1, which contains `main` d265f778 (merged at 2a4c17b0). Before it came the diff red team, five Codex rounds, the NVDA and Narrator passes, a per-class memory comparison, the lead's merge judge, a red team of its fixes, a red team of the last batch, and the whole Windows run on the final head.

- **The chord.** The owner replaced Ctrl+Alt+Q with Ctrl+Alt+O on 2026-11-29 ("Replace Q with O"), after the NVDA pass found Ctrl+Alt+Q held as a global hotkey by another process on the owner's machine (a RegisterHotKey probe; Ctrl+Alt+Shift+Q was free). Ctrl+Alt+O and Ctrl+Alt+Shift+O were probed free and heard working under NVDA and Narrator. The reading navigator's G18 note records it beside L/U and D/G.
- **The fold store's key** (corrected on 2026-12-28 by plan 47 CB-46 46-73, #1955) is an identity the tab hands out to each callout. Each build matches its callouts with those of the last completed build: the same type, marker and title, in order; then a callout a build dropped with that shape; then the callouts left over with one type and marker, by rank. A pair of one old and one new callout whose titles are close ranks by how alike the titles are, and of pairs equally alike, one with the same body ranks above one without; below every close pair is one last rank, a pair that is not close whose bodies are the same (the owner's call on 2026-12-28, "Only if unchanged"); any other pair is not allowed. Of all the ways to pair them, the match takes the one with the most pairs of the first rank, then the most of the second, and so on down; where two ways are equal at every rank, the first new callout takes the earliest old one that keeps the counts, then the second, and so on. Past 4,096 title comparisons for one type and marker, only the pairs with the same body count, in order. A callout still left over is new and starts at its authored marker. CB-26 delivered the key as (the type as written, the fold marker, the title's plain text, its ordinal among callouts with that triple in the whole projection), all from the FFI, in place of the marker line, which the FFI does not carry; the principal's call during the build. A title edit lost that key's fold.
- **The freshness flag** of Design 2 was removed: the first-line rule alone decides which quote opens a callout, and the two shapes stay as guards.
- **R19's lead exclusion** was removed: with the visible space always there, the only lead position one symbol before a title's link is where the link chord lands, so Enter there opens the link (the lead's ruling); a fact walks every lead position.
- **Found and fixed on the way:** the three quote fixes (F2 as a class, F3, F5), a task toggle past block 250 losing the caret, and a reader's caret going to the document's start after a rescan reload of its note, on every line.
- **The diff red team's findings,** among them a real click on the arrow that never reached it (the arrow now handles its press and capture; a real SendInput click folds in the NVDA pass), a fold made during a refresh in flight or a stream, the deferred caret anchor for a partial last block, and the caret carried across a reload.
- **Codex** rounds 1 to 4 brought the paragraph-level caret anchor (a callout's earlier paragraphs never move the caret), rich copy and Find without the spacer and arrow, the copy's paragraph breaks, folds behind failed, retired and streaming refreshes, keys during a far fold, and round 4's three fixes on the owner's answer ("Fix all three, one more round"). Round 5's one medium is an accepted risk.
- **Memory.** A first whole run reached 20 GB in the test host and was stopped at 1 h 02 min (9,293 results, 0 failed). A per-class comparison against `main` found no growth that is CB-26's; the retention is `main`'s own (#2106).
- **The merge judge** (MERGE; 0 blockers, 0 majors, 6 minors, 6 notes) on f2575b8f. Its M1, M2, M3, M6, N1 and N2 were fixed red first:
  - a fold's rebuild runs inside the terminal boundary, so a builder fault is a spoken failure, not a crash;
  - a modifier key alone, or a key or press during a reload's placeholder, keeps a waiting caret;
  - a note that shrank below the caret puts it at the note's end, as `main` does (the fix improves a long note's end);
  - a fold's own terminal failure is spoken;
  - beside M1, a projection whose later chunk failed no longer leaves its stream live for a later key.
- **The judge's delta read on f8ecc3b1:** MERGE, 0 blockers, 0 majors, 0 minors, 2 nits. D-N1 says two test summaries describe the harness's synchronous mode as the product's. D-N2 says one summary names the caret plan where the merge's deferred anchor is what waits. Both are on #1955, with N3, N5 and the last red team's R1 to R6.
- **The last red team** (no blocker, no major) brought:
  - a failed fold's put-back of the reader's choice, for the fold's own build only;
  - contract 39's A-13;
  - its other findings, recorded as accepted risks in the PR.
- **CI's hosted desktop refuses the mouse capture** (#1680). `AClickOnTheArrowFolds` now measures the capture first. It asserts the arrow's press on every desktop and skips where the capture is refused; the fold needs the capture the arrow holds. Evidence for the fold is the local run and the NVDA pass's real click.
- **The whole Windows run on the final head f8ecc3b1:** 9,584 of 9,587 passed, 2 skipped and 1 failed, plus the gate's 244 of 244.
  - The one failure is a `SheetOpeningTests` Move To row. CB-26 touches no sheet, Move To or Files code, and the class then passed 10 of 10 alone, so it is filed as a one-off (#2113).
  - The test host peaked at 27.5 GB in `main`'s own classes (#2106).
  - The gate's diagram journey failed once in CI with #2091's message, passed on the rerun, and passed 10 of 10 locally.
- **Filed at close-out:** #2114. On `main`'s refresh path, a surface merge fault leaves `_memo` on the last full projection, so a return to that text keeps the failure notice. This was confirmed by reading, not run. The fold path's version of it was fixed in this PR.
- **Merged** as da29bf10 on 2026-11-29. The count is found 13 / fixed here 5 / deferred 3 / filed 5.
- **Spec claims that proved wrong:** `inline_block_lookalikes.md.json` also holds F2's shape; the fold rebuild goes through the fetch's own build path, not the republish path; a new AT map row needs a Mac construction, so the chords joined the reading row; the designation's decision is contract 38, which the Windows lane's paths cover; the design's claim that a reader who browses by element could fold holds for NVDA's object navigation, not for Narrator's scan mode (#1955); and a click on the arrow, which the facts first proved by routed events alone, needs the mouse capture, which CI's hosted desktop refuses.

## Red team record

An Opus xhigh red team read this spec, the design, the step 0 report with both spikes, the spike patch and the code at ca5e04f3 on 2026-11-28: 2 blockers, 6 majors, 10 minors, 8 lows. All are taken.

- R1 (blocker): a fold in a note with more than 250 blocks before the callout loses the caret, since the anchor is resolved against the first chunk (`RS:872-881`). Taken: a deferred anchor applied when its chunk arrives (Design 4); the same defect for task toggles is found and fixed (F4).
- R2 (blocker): `CompleteDiagrams` looks at top-level paragraphs only, so a diagram in a callout never lands. Taken (Design 4).
- R3 (major): the list stack outlives a callout. Taken: cleared on every container change.
- R4 (major): widening the census breaks CB-20's caret rule. Taken: a spacer after the hidden words; no widening (Call 2).
- R5 (major): a separator line and a CR reach the title, the key and the parser. Taken: one marker-line helper; F2 and F3 drop line endings; facts for both.
- R6 (major): the blank-first-line guard contradicted Design 2. Taken: the first-line rule is written into Design 2.
- R7 (major): F3 changes a committed parity golden on both hosts, and no parity fixture holds a callout; a path was wrong. Taken: goldens regenerated and listed, a `callouts.md` fixture, the differential census, the path.
- R8 (major): the design told the owner Narrator's scan mode can fold; spike 2 measured that it cannot. Taken: Invoke adopted, the limit on the owner's-eye list (Call 7).
- R9 (minor): F2 fixed one form. Taken: the class, with the quote depth carried to the content step.
- R10 (minor): fold state and timing undefined. Taken: the store is the truth; a fold rebuilds from the published blocks; the peer's routes post the sentence.
- R11 (minor): ordinals per chunk. Taken: one counter per projection.
- R12 (minor): caret drift on nested and state-word folds. Taken: the caret goes to the title's visible start after a title fold; a peer fold moves it to the title when text before it changes.
- R13 (minor): the arrow's place, click and tokens. Taken (Call 3).
- R14 (minor): the Mac's interim value. Taken: core's `role` words with `folded: None`.
- R15 (minor): the History diff left open. Taken: `Paragraph`, two edits at their own lines, pinned.
- R16 (minor): facts that could pass on a wrong build, and missing ones. Taken.
- R17 (minor): the core census module. Taken.
- R18 (minor): double bars in the body. Taken.
- R19 (low): the link arm's "one symbol before". Taken.
- R20 (low): missing phrases. Taken.
- R21 (low): Ctrl+Enter and the priority. Taken: Ctrl+Enter folds as Enter; Medium.
- R22 (low): the visible space. Taken.
- R23 (low): the innermost-quote rule. Taken.
- R24 (low): an in-place navigation clears fold state. Taken: on the owner's-eye list.
- R25 (low, found on the way): a table in a quote renders raw. Call 9.
- R26 (low): stale text, the Swift bindings, `NavigationHelp.cs` outside §6, the landing's bound, the Outline and a folded heading. Taken.
