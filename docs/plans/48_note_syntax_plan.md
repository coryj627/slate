# 48 — One reading of Slate's syntax: delivery plan

Status: delivered. All of §4 is on `main` since 2026-12-30. The owner approved
the comment rule (§3.1) on 2026-12-28. What follows says how it was planned, and
under each step what was built.
Baseline: `main` at 448af042 (#2321).

Covers #2323 and its parts: #2313, #2308, #2309 and #2310. Stylus's slice 2
waits for them
([Waiting for Slate](https://github.com/coryj627/stylus-editor/blob/main/docs/plans/slice-2/README.md#waiting-for-slate)).

"Measured" and "run" below mean a throwaway release build against the
baseline, on one Mac, one run per number. Neither Slate app was run.
"Obsidian" means Obsidian 1.14.4 on that Mac, with its default settings and a
throwaway vault: what its reading view shows, what live preview marks as a
comment, and what its metadata cache lists.

## 1. What Stylus is waiting for

| Stylus spec | State | Unblocked by |
|---|---|---|
| 1 saving, 5 callouts, 6 lists | Can be built now | nothing here |
| 3 print, 7 note's name, 10 check against Slate | First part can be built now | second part: NS-4, through specs 2 and 4 |
| 2 one reading without comments | On hold | NS-3, NS-4 |
| 4 wikilinks, blocks, tags | On hold | NS-4, then spec 2 |
| 9 colors for tags and comments | On hold | NS-4, then specs 2 and 4 |
| 8 embeds | Waits for spec 4 | NS-4, then spec 4 |

The table is from 2026-12-28. Nothing in it waits for Slate any more. Stylus
still has to move its pin, revise specs 2, 4, 8 and 9 and
the held parts of 3, 7 and 10, and have them reviewed again.

## 2. What the check found

All four reports reproduce at the baseline. These points change the plan:

1. **#2313 does not block everything.** The slow scans (#2310) and the false
   links, citations and block ids (#2308, #2309) do not depend on the comment
   rule. Work can start before the decision.
2. **The comment rule reaches further than #2313 says.** The tag index
   (`tags_db.rs`) and the reading view (`reading.rs`, `inline_spans`) both
   read `highlight_spans`. In ``Use `%%` for [[Note]] and `%%` again.``, the
   reading view shows `[[Note]]` as plain text, not a link. With `#lost` in
   that place, the tag is not indexed.
3. **Option 2 of #2313, as worded, uncovers text that is hidden today.** See
   §3.1.
4. **"Leave out formulas" needs care, or real links are lost.**
   `extract_math_blocks` pairs a stray `$$` with the next one, however far
   away. `Cost is $$ here.`, a paragraph with `[[Kept]]`, `And $$ there.` is
   one formula to it, and so is `$HOME to [[Kept]] and $`. A link dropped
   there would leave the backlinks, and a rename would no longer update it
   (`link_rewrite.rs` uses `extract_links`).
5. **More inputs are slow than #2310 lists.** Each of these also takes four
   times as long for twice the length, at 100 KB:

   | Input | Function | Time |
   |---|---|---|
   | `[a [a [a … ]`, closed, no `@` | `extract_citations` | 0.8 s |
   | The same, ending in an email address | `extract_citations` | 1.2 s |
   | `[[|[[|[[| … ]]`, closed, no target | `extract_links` | 0.5 s |
   | One long paragraph with many `^id`s | `extract_blocks` | 2.2 s |

   So fixing only the unclosed bracket is not enough. `highlight_spans` pays
   for links and citations together: 3.8 s for 100 KB of `[`.
6. **A heading takes a block id too.** For `# Title ^base` and then
   `Actual answer ^base`, `#^base` resolves to nothing: `extract_blocks`
   marks the id as seen, then finds no block for the heading. Same cause as
   #2309. And with one blank line between a paragraph and `# Title ^hid`, the
   id goes to that paragraph, together with the heading's line.
7. **Link addresses are indexed as tags.** `[x](#part)`, `[[#Part]]`,
   `<https://e.org/#frag>`, a link's title and `$a #b$` each add a false tag
   to the vault. #2323 needs this fixed. No issue names it.
8. **The grammar goal is reachable.** A program that calls only the
   extractors, `markdown_spans` and `extract_math_blocks` is 0.7 MB. One that
   calls `highlight_spans` is 18.7 MB.

## 3. Decisions

### 3.1 Which `%%` counts (#2313): approved by the owner, 2026-12-28

Each rule was run on Slate's own test notes, the two notes of the issue, and
comments that hold a lone backtick or `$`:

| Rule | Issue, note 1 | Issue, note 2 | `` %% ` %% `` twice (Slate's test) | ``%% hidden ` %% visible ` `` |
|---|---|---|---|---|
| Today | shows private text | shows private text | right | right |
| Option 2 as worded | right | shows private text | **shows hidden text** | right |
| `%%` in inline code is never a mark | right | shows private text | right | **shows hidden text** |
| Option 3 as well | right | right | **shows hidden text** | right |
| **Approved** | right | flagged, see below | right | right |

**The rule: whichever begins first wins.**

- Inline code or a formula that begins outside a comment is literal. A `%%`
  in it is no mark.
- Once a comment is open, a backtick or `$` in it means nothing, and the next
  `%%` closes it.
- A `%%` in a code block never opens a comment. It still closes one, as
  today.
- **Say when it is unclear.** If a `%%` in a code block closed a comment, the
  function also returns the place from which the pairs would differ if it had
  not. A comment that opens after text and closes on a later line is unclear
  too (see below). Whatever leaves comments out (Stylus, and export, #812)
  hides from there to the last `%%`. The editor ignores it.

This changes one of the eight notes in
`comment_precedence_and_pairing_share_one_opaque_model`: the second,
`` `%%` [hidden](x) %% ``, where the link becomes visible. That is the note
#2313 names. `real_comment_closes_at_next_lexical_marker_inside_a_fence`
stays as it is.

Option 3 is not recommended for another reason too. A comment would no longer
end at the next `%%`, and `CommentIndex`, which keeps typing fast, relies on
that.

**What Obsidian does.** Its two views do not follow one rule:

| Note | Reading view | Live preview |
|---|---|---|
| Issue, note 1: a `%%` in inline code, then a comment | ignores the `%%` in code | the same |
| The same with the `%%` in a formula | ignores it | **opens a comment there** |
| `` `%%` [hidden](x) %% `` | shows the link | shows the link |
| ``%% hidden ` %% visible ` `` | the second `%%` closes | the code hides the second `%%` |
| Issue, note 2: a `%%` in a code block, inside a comment | it closes, so **the private text shows** | it does not close |
| `a %% b`, new line, `c %% d` | **no comment, all shown** | a comment over both lines |
| `100 %% x`, then `%%hidden%%` on a later line | hides only `hidden` | pairs the stray `%%` with the next one |

- On 17 notes made from the issue, most of Slate's test notes, and comments
  with a lone backtick or `$`, the approved rule shows and hides the same
  words as the reading view.
- The reading view also shows the private text of issue note 2, and live
  preview does not. So the end really is unclear there, and `unclear_from`
  is needed.
- The last two rows are where the approved rule differs from the reading
  view. The reading view lets a `%%` with text before it on its line open a
  comment only if the comment closes on that line. (After a list or quote
  mark, it may close later.)

**Do not copy that line rule. Report the place as unclear instead.** With the
line rule, `a %% b`, new line, `c %% d` would show text that Slate hides today
and that live preview marks as a comment. So a comment that opens after text
and closes on a later line also sets `unclear_from`, at its opening `%%`.
Stylus and export then hide the later comment in the last row too. The cost:
in Slate itself a stray `%%` still pairs with the next one, as today.

**After a comment, the text is read afresh** to the end of its paragraph or
list item, as if the comment were plain. A backtick or `$` in the comment
pairs with nothing after it. Obsidian's reading view does the same. The editor
and the new function do this for links and citations too (NS-4), as do Slate's
own reading view and its index since then (§4).

### 3.2 Taken here unless the owner objects

| Question | Answer |
|---|---|
| What is a formula, for leaving things out? | What both the parser (`ENABLE_MATH`) and `extract_math_blocks` take for one, and a `$$` block that begins a paragraph, as the editor finds it (`interaction_display_math_ranges`). The notes of §2 point 4 keep their links. What is shown as math does not change. |
| A citation in the text of a Markdown link or image | Not a citation, in any form: `[@a](u)`, `[see @a](u)`, `[@a][r]`, `![@a](i)`. The reading view already does this. A wikilink or tag there still counts. |
| Whose reading decides what is code? | The caller's: it says which of the parser's options it uses. The default is Slate's. Stylus can ask twice, once with each, and hide what either hides. |
| `[[#Part]]`, with no note name | The new function lists it. `extract_links` still leaves it out, so the index does not change. |
| Links and block ids inside comments | They stay in the index, as today. A rename must still update a link in a comment. Only the new function leaves them out. |

Obsidian agrees with the first row: in its reading view and its cache,
`[[Kept]]` stays a link in both notes of §2 point 4. (Live preview takes the
stray `$$` for a formula.) Its cache also keeps links and block ids in comments,
leaves out block ids in code and formulas, and lists no tag for the cases in §2
point 7, while `[a #b](u)` keeps its tag. (Corrected on 2026-12-30: this said
that it leaves out ids in comments.)

## 4. The work

Four PRs, merged one at a time in this order, because they change the same
files. Each is one `claude/…` branch from `main`, tests first.

### NS-1: the scans take time in proportion to the note (closes #2310)

Built on 2026-12-28, on `main` since b7e6dc63. The results do not change, so
no reindex.

- `citations.rs`: go through the brackets once. Keep the next `]`, the next
  paragraph break and the next usable `@`, and do not search for them again
  at each `[`.
- `links.rs`: the same for `[[`, including the closed case with no target.
  Replace the linear `in_any_range` with a cursor.
- `blocks.rs`: cursors for excluded ranges and owning blocks, one line table
  in place of `line_range` from the top, one preview for each block.
- `tasks.rs`: finding tasks read every code range for each line. It passes
  each range once now, with the cursor that links and block ids use.
- **Tests.** Keep the old scanners as `#[cfg(test)]` oracles, and compare on
  random and exhaustive short notes. For speed, count steps where possible:
  a ratio of times fails on a busy runner. Inputs: `[`, `[[`, the four in §2
  point 5, and 300 KB of short paragraphs with ids.

### NS-2: nothing in code or a formula is a link, citation or block id (closes #2308, #2309)

Built on 2026-12-29, on `main` since b676e092. The owner added two of
Obsidian's rules for block ids that day: an id on a heading is a block id, and
the last of two equal ids wins.

- One internal type, `BodyLinks` in `links.rs`, gives the literal ranges: code
  blocks, inline code, formulas by §3.2. The extractors and the highlighter
  share it. The parses for formulas run only when the note has two `$`.
- **What begins first wins,** between a formula and a link. In
  `[[a$b]] and [[c$d]]` both links stay: the `$b]] and [[c$` between them is no
  formula. An inline formula with a digit right after it is none either
  (`$a [[Kept]] b$5`). Obsidian lists all three links.
- Code in the text of a Markdown link is literal too. Until now
  `` [`[[x]]`](u) `` gave a link to `x`.
- An `@` in code or a formula gives a bracket no key. The rest of the bracket
  still counts: `[see $x$ in @a]` is a citation of `a`.
- Citations in link and image text are dropped.
- `extract_blocks` leaves out inline code and formulas **before** it chooses
  between equal ids, and an id with no block no longer takes the name. An id
  on a heading names the heading alone, and no longer the paragraph above it.
  In a list item or a quote, the item or the quote stays the block.
  (Changed on 2026-12-31, #2360: in a list, the innermost item that holds the
  id, with all that is under it.)
- Obsidian takes an id only at the end of its text. Slate also finds one in the
  middle (`See ^id for more.`). It still does, so that no embed breaks, but
  such an id never wins over one at the end.
- **The editor's window.** A `$$` block can cross blank lines, so typing `$$`
  can change links far below the window that is highlighted again.
  `highlight_window` needs to fall back to the whole note there, as it does
  for code blocks. Add `$` to the alphabets of the tests that compare window
  and whole note. The window reads the note to see whether a `$$` pair crosses
  it only if there is a `$$` on both sides of an end of the window, and the
  window has a `$$`, `[`, `<` or `@`. As with a fence, links below a `$$` that
  was deleted get their color back at the next full pass. Since #2362 it also
  reads the note without what its comments say: a `$$` in a comment pairs with
  none outside it, so the marks below can pair up differently.
- **Reindex:** migration 043, with `UPDATE files SET size_bytes = -1`, as 038.
  Without it, notes that have not changed keep the false rows. It also builds
  `blocks` again, whose `CHECK` did not allow a heading.
- **Fixed with it:** a scan resolved the links of a note it read again before it
  removed the rows of files that were gone. If such a file had been moved
  outside Slate, the link stayed on its old place. The reindex reads
  every note again, so the upgrade would have met this far more often. The scan
  now resolves those links again.
- **Tests.** Each row of #2308 and #2309 with a real one after it, the notes
  of §2 points 4 and 6, and a rename that still updates a link between two
  stray `$$`.
- **In the reading view,** a wikilink or citation in an inline formula is plain
  text now. A Markdown link there is not yet: see NS-3.
- **Cost.** In a note with `$$` blocks above and below the line being typed, a
  key press takes about 7 ms for each MB of the note (a build with light
  optimization, one Mac). Without them it stays flat, under 0.01 ms. If the note
  has a comment too, it takes about 34 ms for each MB since #2362.

### NS-3: comments and tags follow one rule (closes #2313)

Built on 2026-12-29, on `main` since ab7769b1. It follows the rule in §3.1.

- A new module, `comments.rs`, pairs the marks and finds the unclear place.
  `scan_comments` is gone. A list mark counts as such with its checkbox too, so
  `- [ ] %%` may close on a later line. `# %%` may not.
- No tag in a link's address or title, an autolink, an HTML tag, a formula,
  or `[[#Part]]`. `[a #b](u)` keeps its tag. Checked in Obsidian and added: no
  tag in a whole HTML block, a link's definition (`[r]: u#x`), a bare address
  (`https://e.org/#x`), or after a backslash (`\#x`).
- **In the reading view,** `$[f](x)$` is plain text now, as in the index, which
  has had no such link since NS-2.
- **Fixed with it:** a tag in a heading was in no tag list, because the editor
  colors the heading over it. Obsidian lists it. The index has its own function
  now, `inline_tags`. The colors do not change. It also reads the note without
  its properties, so three backticks there no longer turn code into tags.
- **Reindex:** migration 044, as 043.
- **Tests.** Every note in §3.1, with CRLF too, and the unclear place. The
  pairing against a simple version that asks the parser again after each
  comment, on all short notes. The window comparison and the `CommentIndex`
  checks with backticks, `$` and tags next to `%%`. The tag index and the
  reading view for §2 point 2.
- **Cost.** None that can be measured, on a key press or a whole note.
- **VoiceOver:** text that was plain becomes a link in the reading view, and
  links in formulas become plain, so a short pass on such notes, with the
  phrases in the PR.
- **Deferred:** the editor's colors still come from reading the properties as
  Markdown. Three backticks at the start of a line there, also in a block of
  text (`k: |`), take the code colors from the note's body. It was so before.
  The fix is in how `DocBufferState` keeps the structure of the note while
  typing.

### NS-4: the public function (closes #2323)

Built on 2026-12-29, on `main` since 99dee000. A new module, `note_syntax.rs`:

```rust
pub fn note_syntax(source: &str, body_start: usize, dialect: NoteDialect) -> NoteSyntax;

/// What the caller's parser knows beside Slate's. The default is Slate's.
pub struct NoteDialect { pub footnotes: bool, pub tables: bool, pub task_lists: bool }

pub struct NoteSyntax {
    /// In order. Only a Markdown link may hold another item.
    pub items: Vec<SyntaxItem>, // range, and kind with its parsed parts
    /// From here on, it is unclear where a comment ends (§3.1).
    pub unclear_from: Option<usize>,
}
```

- **A dialect, not a reading.** This plan had the caller pass what its parser
  took for code. The function also has to read the note again after a comment,
  so it needs the parser's options, not one result. The options are the whole
  difference between Stylus and Slate.
- Kinds: comment, wikilink, embed, Markdown link, citation, tag, block id.
- `body_start` is taken as given. The function never looks for properties, so
  #2299 cannot reach it.
- **Which one counts:**
  - A comment is one range from `%%` to `%%`, also over a code block, and
    nothing in it is an item. A link that runs into one is none. A Markdown
    link may hold a whole comment, and its text and address leave it out.
  - Nothing begins in code, a formula, HTML, or a link's address, title or
    definition.
  - Of a wikilink and a Markdown link that overlap, the one that begins first
    counts. A wikilink owns all of its text, also the code in it, as in
    Obsidian.
  - A citation in brackets stays in its block and runs into no link or
    comment. If it would, only its `@key` is a citation.
  - Of equal block ids, the last one that shows counts.
- **After a comment, the text is read afresh** (§3.1) for every kind.
- The editor's colors take comments, wikilinks, citations, tags and inline code
  from this module. The tag index does too.
- No FFI: Stylus uses the crate directly, and the hosts keep
  `highlight_spans`.
- **Reindex:** migration 045, as 044. Links, citations and block ids in the
  index are what they were. The tags are not, in rare notes: a tag after a
  comment that holds a lone backtick or `$`, or in a citation that holds code.
- **What changes in the editor's colors,** all in rare notes:
  - A link, a citation or code after a comment that holds a lone backtick or
    `$` counts now.
  - `[[Note]]` or `@key` in HTML, or in a link's address or title, has no
    color.
  - Code in a wikilink or citation no longer takes the color of the whole.
  - `[@key [[Note]] …]` and `[@key [text](u) …]`: the key and the link each
    have their color.
- **In the reading view,** `[[Note|the `code` name]]` is a link now. It was
  plain text. Nothing else changed in the notes of the VoiceOver pass.
- **Fixed with it:** after a comment, a pair of `$` that is no formula
  (``$`%%` $``, `$a$5`) hid the inline code in it from the pairing of the marks
  (NS-3). A `%%` in that code opened a comment.
- **Tests.** Each kind next to and inside each other kind, with a real one
  after it. The rules above on all short notes and on random ones, and a
  comment against the same note with a plain word in its place. The slow
  inputs of NS-1 through this function. `highlight_spans` against `main` on
  5.5 million random notes: every difference is one of those above, and the
  links, citations and block ids of the index are the same in all.
- **Cost.** A key press takes as long as before. Coloring a whole note of 1 MB
  takes 19 ms instead of 16, or 35 instead of 33 with formulas.
- **No grammars.** `scripts/check-small-programs-link.sh` builds a small program
  that calls only this function, and fails if it has a tree-sitter symbol. This
  is exact where a size limit is a guess. It runs in `make ci` and the Rust
  lane. It is not a WebAssembly build; that check is #2155.
- **VoiceOver:** a pass on six such notes, with the phrases in the PR.
- **Left for later, done since:** the index did not follow the last rules. See
  "the index follows the same rules" below.

### After NS-4: the reading view hides comments (#2351)

On `main` since dc24b1d7. The owner's call, 2026-12-30: hide them, as Obsidian
does. Until then the
reading view parsed its text with the comments in it, so it showed them, made a
link of a Markdown link in one, and let a lone backtick in one make code of what
follows.

- `reading.rs` walks the note as the index and the editor read it: each comment
  is a plain word. What a block shows has no comment in it. Its place in the
  note stays, so both apps and printing follow without a change of their own.
- A block that holds only a comment is left out. A list item stays, as in
  Obsidian: its bullet, number or checkbox shows. Obsidian also leaves an empty
  heading, paragraph or quote, which a screen reader would stop at.
- A callout whose title is a comment shows its default title, not an empty one.
- **It hides exactly what the editor colors as a comment.** Obsidian's reading
  view differs in three places. It shows a comment that opens after text and
  closes on a later line (§3.1), and one in an HTML block. And it hides all that
  follows a `%%` that never closes, if that `%%` begins a paragraph.
- From `unclear_from` on, it does not hide more than the comments: the reader
  is the note's author, and text that is missing is worse here than text that
  shows.
- The comparison of two versions of a note still sees comments.
- **Deferred:** the card of an embedded note shows that note's raw text, so its
  comments too. `resolve_embed` reads only the part of the file it needs, and a
  comment can begin before that part.

### After NS-4: the index follows the same rules

On `main` since ae7df3fb. Asked for by the owner on 2026-12-30. `extract_links`, `extract_citations` and
`extract_blocks` take their items from `IndexSyntax` in `note_syntax.rs`. The
index has every link and citation that the editor shows, and every block id.

- `[[Note]]`, a citation or an id in HTML, or in the address or title of a link,
  is none. A link after a comment that holds a lone backtick, `$` or bracket is
  one.
- **What it has beside the editor's items,** so that a rename reaches it:
  - What is in a comment. Each comment is read by itself, and nothing that
    begins in one ends outside it.
  - A link that begins outside a comment and runs over it or into it, as
    `[[Note|text %%c%%]]`.
- Obsidian's index gives the same links for the 30 notes in the test
  `the_index_lists_the_links_that_obsidian_lists`. It never lists a reference
  link (`[text][label]`); Slate does.
- **A citation owns no wikilink.** `[[@key]]` is a link to the note `@key` and no
  longer also a citation of `key`. The editor and the reading view already
  showed it so.
- **Reindex:** migration 046, as 045.
- **Fixed with it:**
  - A rename took the first `](` in a Markdown link for the start of its
    address. In `[![a](i.png)](Note.md)`, renaming the note wrote its new path
    over `i.png`.
  - The editor missed a link whose address holds a comment with a space or a
    `>` in it, and what follows a lone backtick on a line that also holds three
    backticks and a comment.
- **Not fixed:** a lone backtick in one line, and in the next, after four spaces,
  three backticks and a comment that holds a backtick. The lone one still pairs
  with the one in the comment, as it did before.
- **Cost.** For a note of 1 MB, finding the links takes 15 ms instead of 8, or up
  to 52 instead of 8 if it is full of comments. A note without an `@` no longer
  costs the 10 ms for its citations.

### After NS-4: empty properties and the outline (closes #2299, #2298)

On `main` since 202461d8. Asked for by the owner on 2026-12-30.

- **#2299.** `---` on the first two lines is an empty properties block, as in
  Obsidian, and all below it is the note's text. A new property goes into the
  block. The apps take a note without properties text for one without a block,
  so an empty block has a blank line as its text (`EMPTY_BLOCK_SOURCE`).
  Otherwise the next save of the note's text would drop the two lines.
- **#2298.** The outline has the headings that the reading view shows. A table
  with `---` under it is none. What is in a comment is none either, and a
  heading's text leaves its comments out. Obsidian's outline shows them.
- **Reindex:** migration 047, as 046.
- **Checked and left:** tasks, block ids, citations and embeds also parse without
  tables. Of 200,000 random notes, one had other code or HTML blocks with tables
  on: four spaces before the line after a table.
- **Deferred:** the editor still colors a table with `---` under it as a level 2
  heading (`highlight_spans` parses without tables). A fix changes what a screen
  reader says in the editor, so it needs its own pass.
- **Fixed with it:**
  - When the last property goes, and the text below begins like a properties
    block, an empty block stays. That text became the properties before.
  - A heading over two lines ran its words together: `Researchmethods`.
  - The editor colored a link that is none after a comment that hides `<div>`,
    if `<script>` or the like follows (since NS-4). A random test on `main`
    found it.

## 5. Order

```
NS-1 (#2310) ─► NS-2 (#2308, #2309) ─► NS-3 (#2313) ─► NS-4 (#2323) ─► Stylus: pin, specs, review
```

Stylus's specs 1, 5 and 6, and the first parts of 3, 7 and 10, do not wait.

#2310 and #2309 can close before #2323: its list links to them.

## 6. Risks

| Risk | Answer |
|---|---|
| A formula rule that is too wide drops real links, and a rename then misses them | The rule of §3.2, and the rename test in NS-2 |
| The highlighted window goes stale after a distant `$$` or `%%` | The fallback in NS-2, and the comparison tests |
| Three updates (NS-2 to NS-4) each reindex the vault once | Accepted. Slate has no release yet |
| Private text is shown where a comment's end is unclear | `unclear_from`, and each consumer hides more |
| Each PR touches `crates/`, so each runs the whole Windows lane | Four PRs and no more; batch the pushes |

## 7. Not in this plan

- #2155, the WebAssembly lane: on `main` since PR #2334. #2299 and #2298 stood
  here too and are done since (§4).
- `[[#Part]]` as a working link in Slate's own reading view.
- Changed after this plan, on 2026-12-31, each as Obsidian 1.16.2 does it. The
  owner decided the last two:
  - The backslash of `\|` is no part of a wikilink's target, in a table or not
    (#2359).
  - An id on a nested list item names that item. The block of an item takes in
    all that is under it. In a quote, the outermost quote stays the block
    (#2360).
  - A second `[[` ends a wikilink that is still open, also after a `|` (#2361).
- Places where Obsidian and Slate still differ, found on the way:
  - A tag in a comment is listed by Obsidian, not by Slate.
  - Obsidian takes no tag right after punctuation, as in `(#a)`, `"#a"` or
    `-#a`, and none in the text of an image. Slate takes both.
  - Obsidian compares block ids without regard to case: of `^Base` and then
    `^base`, only the second counts. To Slate they are two ids.
  - An id on its own line after a blank line, or right under a heading, names
    the block above it in Obsidian. In Slate it is a paragraph of its own.
  - Obsidian's inline formula can go over a line end. Slate's can't, so Slate
    keeps the link in `$a`, new line, `[[Kept]] b$`.
- #812, export. It should use NS-4, and hide from `unclear_from`.
