# Runbook: VoiceOver feature-completion test

End-to-end verification that a VoiceOver user can complete every shipped feature's documented task against a real vault. **The keyboard drives the app; VoiceOver observes** — a step passes only when VO's actual speech (and, for mutations, the file on disk) says it did. This is how a blind user experiences the app, and it catches what AX-tree inspection cannot: wrong utterances, silent actions, focus limbo, live-region races.

First executed 2026-06-10 against `main @ 798d536` (verdicts below). Driver: [`scripts/vo.sh`](../../scripts/vo.sh).

## 1. Preconditions

Run all four before any feature step. The first run of this suite lost an hour to these.

**1. Build and launch the `.app` bundle — never the bare binary.**

```sh
./scripts/build-mac-app.sh --bundle
open -n apps/slate-mac/.build/debug/SlateMac.app
```

The bare SwiftPM binary is invisible to VoiceOver — only a LaunchServices-registered bundle attaches to the AX system (documented in `build-mac-app.sh`).

**2. Accessibility permission for your terminal/driver process.**

```sh
osascript -e 'tell application "System Events" to get name of first application process whose frontmost is true'
```

If this errors, grant the calling app in System Settings → Privacy & Security → Accessibility. Without it, every synthetic keystroke fails.

**3. Enable "Allow VoiceOver to be controlled with AppleScript."**

The pref alone is **not** sufficient on current macOS — `defaults write com.apple.VoiceOver4/default SCREnableAppleScript -bool true` round-trips but VO still rejects commands with error `-1708` ("doesn't understand the message"), and the old root sentinel was migrated away (`/private/var/db/Accessibility/.VoiceOverAppleScriptEnabled-Migrated`). What works is the **VoiceOver Utility → General checkbox**. Headless path (no admin auth required):

```applescript
tell application "System Events"
  tell process "VoiceOver Utility"  -- open -a "VoiceOver Utility" first
    set cb to checkbox 2 of splitter group 1 of window 1
    -- checkbox 2 = "Allow VoiceOver to be controlled with AppleScript"
    perform action "AXPress" of cb   -- `click` does NOT toggle it; AXPress does
  end tell
end tell
```

Then verify: `scripts/vo.sh ping` → must print nothing and exit 0 (any `-1708` means the checkbox didn't take; restart VO and re-check).

**4. Start VO and back up the vault.**

```sh
scripts/vo.sh start-vo
VAULT="${VAULT:-$HOME/Library/Mobile Documents/com~apple~CloudDocs/demo-vault}"
cp -R "$VAULT" "/tmp/demo-vault-backup-$(date +%Y%m%d-%H%M%S)"
```

The demo vault is the canonical fixture — its own `README.md` is a manifest of what each note exercises, **including three deliberately broken things** (a broken wikilink, an unresolved cite key, malformed LaTeX). Read it first; build probes from it.

## 2. Driver vocabulary (`scripts/vo.sh`)

| Command | What it does |
|---|---|
| `start-vo` / `stop-vo` | Start/stop VoiceOver (open -a, Cmd+F5 fallback / quit, pkill fallback) |
| `ping` | Prove AppleScript control is live (`-1708` = checkbox off) |
| `last` | VO's last spoken phrase — the primary assertion source |
| `under` | Text under the VO cursor — position-stable, survives live-region chatter |
| `vo-move <dir> [n]` | Move the VO cursor (right/left/up/down), print landing text |
| `vo-into` / `vo-out` | Interact into/out of a container (tables, lists, sheets) |
| `vo-act` | Press the item under the VO cursor (VO+Space) — the reliable activation |
| `vo-first` | Jump the VO cursor to the window's first item (walk anchor) |
| `activate` | Bring the app frontmost (`SLATE_APP` env, default `SlateMac`) |
| `keys "<char>" [mods]` / `key <code> [mods]` | Synthetic keystrokes (codes: 36 Return, 48 Tab, 53 Esc, 49 Space, 125 Down, 126 Up) |
| `wait-phrase <substr> [s]` | Poll `last` until a substring lands (live-region announcements) |

## 3. Cross-cutting gotchas

These seven cost the most time. Internalize before scripting.

1. **VO AppleScript syntax hangs off the cursor object.** `tell application "VoiceOver" to tell vo cursor to move right` / `move into item` / `perform action`. The flat form `move vo cursor right` is a syntax error (-2740). Enum names come from `sdef /System/Library/CoreServices/VoiceOver.app`.
2. **`last phrase` returns the current visual line (~50 chars, soft-wrapped) inside text views** — not the file line. Arrow-down counts don't map to file lines in wrapped paragraphs; match on substrings of the target line instead of counting.
3. **Typing echoes overwrite live regions.** Every synthetic keystroke becomes a spoken echo that lands in `last phrase`, racing announcements like "Search returned N results." Poll fast (0.4–0.6 s), match substrings, and treat a missed announcement as "not captured," not "did not fire" — re-test before filing.
4. **AX `set focused to true` does not reliably make NSTextView first responder.** Typing then goes elsewhere while the AX tree looks right. A real `click at {x,y}` (center of the text area via AX position/size) always works. **Verify input landed by reading the buffer back** (`value of AXTextArea contains <sentinel>`) before asserting anything about save behavior.
5. **Walk conditionally, never by fixed step-count.** Panel stacks reorder and resize per note (properties/backlinks/tasks counts change the walk length). Anchor with `vo-first`, walk with a substring stop condition, and expect disclosure groups to be collapsed (the Outgoing-links group starts collapsed; `vo-act` on its heading expands it — the heading announces its count either way).
6. **Keyboard selection is silent at HEAD** (file list and palette results — issue #414; search result and recent-search rows are read by VoiceOver on every focus move since #1412, "<file>.md: <snippet> button", and Down/Up reach them since #1113). Arrow keys move selection without VO announcing the row; only side-effect live regions speak ("Outline, N headings."). Drive row-level assertions through the VO cursor (`vo-into` + `vo-move down`), which reads rows correctly.
7. **`last phrase` is what VoiceOver was given, not what it said.** It changes when VoiceOver queues a phrase: a low-priority announcement posted while a long one plays shows up in `last phrase` at once and is spoken seconds later. Every read VoiceOver makes (focus, caret, the element under it) stops the phrase in progress, so of several phrases a few milliseconds apart only the last is heard whole. To know what was heard, read VoiceOver's speech queue in the unified log while the step runs (reading the log changes nothing): `/usr/bin/log stream --style compact --level debug --predicate 'process == "VoiceOver" AND (category == "CoreSynthesizer" OR category == "TTSSpeechQueue" OR category == "AudioQueue")'`. `Run Item => Utterance [ id: … ]` starts a phrase, `Completed utterance with id …` ends it, and a `Stopping audio queue, canceling N pending buffers` just before the end means it was cut off (N = 0: nothing had played yet). The text is private in the log; pair each run with `last phrase` by order. (In zsh, call `/usr/bin/log`: bare `log` is a shell builtin.)

## 3b. Dynamic Type & Reduce Motion (behavioral, cross-cutting)

These are **behavioral** checks that unit tests can't do (the `\.dynamicTypeSize` override isn't honored by headless `ImageRenderer`/`NSHostingView`, and animation timing isn't observable from XCTest) and that `a11y-check` only catches as *static* anti-patterns (`fixed-font-size`, `line-limit-1`, `animation-missing-reduce-motion`). Run them manually on every new U1–U5 surface — a surface can pass those static rules and still truncate at XXL or animate under Reduce Motion.

1. **Dynamic Type reflow.** System Settings → Accessibility → Display → **Text size**, raise to the largest step (or the app's largest supported size). Walk each new surface: text must **reflow/wrap, never truncate or clip**; controls stay reachable; no horizontal-scroll trap. Reset after.
2. **Reduce Motion.** System Settings → Accessibility → Display → **Reduce Motion** ON. Trigger every animated transition on the surface (sheet present/dismiss, scroll-to-anchor, expand/collapse, mode/tab switch): motion must be **removed or replaced with a crossfade**, never a large translate/scale. Confirm the view reads `@Environment(\.accessibilityReduceMotion)` and honors it. Reset after.

Report PASS/FAIL per surface alongside the VO paths in §7.

## 4. Navigation primitives (the paths that work)

- **Open any note: search-open.** Focus the editor region (see next bullet), `keys f cmd shift` (vault search moved to ⇧⌘F in #874; bare ⌘F now opens the note find bar), type a phrase unique to the target note (pull one from the note via grep), `wait-phrase "returned"`, then `key 36` — **Return on the field activates the top result**. In editing mode its note's editor takes keyboard focus at the hit's line and VoiceOver reads it (`"Note content for <file>. edit text Line N …"`); mac posts no `"Opened <file>, line N: …"` then (#1472), so wait on `"Note content for"`. In reading mode it announces `"Opened <file>, line N: …"`. This is the workhorse; it replaced fragile list walking entirely. (Return on a focused result *row* opens it too, since #422, as Space does; ⌘Return on a focused row opens it in a new tab, since #1113. A row can take focus only with Keyboard navigation on — System Settings ▸ Keyboard; #1377.)
- **Recover editor focus: palette round-trip.** `keys p cmd shift` then `key 53` (Esc) — the palette restores focus to the prior first responder and VO announces it ("Note content for <file>. edit text"). Works whenever the editor was the last responder; otherwise Tab once from the window. Since #1378 a search-open needs neither: the opened note's editor takes keyboard focus at the hit's line. Since #1113 the search overlay's Esc does the same: it gives focus back to the element that had it when the overlay opened.
- **Select a file row deterministically (plumbing, not evidence):** AX-set `selected` on the matching row of the Files sidebar outline (match on the row's static-text concatenation). Selection opens the note. Use only to position; collect evidence via VO afterward.
- **Open the vault from the welcome screen:** focus lands on "Open Vault…" at launch (VO announces it with its hint). `key 49` (Space) → panel announces "Choose a folder of Markdown files to open as a vault." → `key 5 cmd shift` (Go to Folder) → type the vault path → Return → click/act the panel's "Open" button (`button "Open" of splitter group 1 of window "Open vault"`).
- **Caret placement inside the editor: use `scripts/ax-set-caret.swift`, NEVER System Events.** System Events' `set value of attribute "AXSelectedTextRange" of … to {offset, 0}` **silently no-ops** — the AppleScript list never marshals into an AXValue CFRange, and SE's read-back of the same attribute is garbage, so a "verify" through SE confirms nothing. This exact trap produced the false finding behind #412: the caret stayed at end-of-document, and Cmd+E truthfully announced "No embed at cursor" for a caret that was never inside the embed (raw-AX probe 2026-06-10: app-side `AXUIElementSetAttributeValue` succeeds and the caret moves; the same write through SE leaves it untouched). Park carets with:

  ```sh
  swift scripts/ax-set-caret.swift SlateMac "![[Whipped cream]]" 5
  ```

  which sets the caret via raw `AXUIElementSetAttributeValue` (the raw AX interface assistive clients drive) and exits non-zero unless an **independent raw-AX read-back** confirms the caret landed at the requested offset. Treat a non-zero exit as "caret not parked" and stop — do not proceed to assert on caret-dependent behavior.

## 5. Mutation hygiene

1. Back up the vault before anything (§1.4); record the file count.
2. Order read-only milestones before mutating ones: **A → B → C → D → J → K → L → E → Q first; G → F → H → I last.**
3. Pair **every** mutating step with a disk probe in the same breath: VO phrase **and** `grep`/`diff` on the target file. A VO announcement without the disk diff proves nothing (the editor-save bug shipped exactly that way — silence *and* no write).
4. Snapshot per-file before toggles (`cp file /tmp/before.md`), diff after, restore intended-but-unneeded toggles at the end.
5. Close out with the audit: `diff -rq <backup> "$VAULT"` — the only acceptable differences are the app's `.slate/` cache and artifacts you intended to create (e.g., a template-created note). List them in the report.
6. Restore machine state: `scripts/vo.sh stop-vo`, quit the app, note that the VO Utility AppleScript checkbox stays enabled.

## 6. Per-milestone test paths

Each path: steps → expected utterance (quote what VO must speak) → probe. Adjudication: PASS requires the quoted phrase captured; mutations additionally require the disk probe. A documented FAIL with evidence is a completed test.

### A — Vault + file list (M1)
1. Launch bundle; expect focus announce: **"Open Vault… button"** + folder-picker hint.
2. Space → panel: **"Choose a folder of Markdown files to open as a vault."**; Go-to-Folder → vault path → Open. Window renames to the vault.
3. **Walk the Files tree.** Before the walk, list the Markdown files on disk by vault-relative path (for example, run `find . -name '.?*' -prune -o -type f -iname '*.md' -print` from the disposable vault; it skips names that start with a dot, as Slate does). Use `vo-first`, then `vo-move right` until `under` reports **“Files sidebar table”**. Continue past the similarly named groups. Use `vo-into` and inspect the first row before moving down. At each collapsed folder, use Right Arrow (`key 124`); if it stays collapsed, use `vo-act`. Check for the expanded state, then use `vo-move down` through the children. Repeat at nested folders and continue to the last row.
4. **Verify reachability and speech per file.** At each Markdown landing, record the vault-relative path from the VoiceOver cursor (`under`) and the raw speech for that same move (`last`; capture the speech queue as in §3.7). The utterance must include the file’s name, for example **“Showing README.md.”** The path distinguishes files with the same name in different folders. Pass when every inventoried path has its own cursor landing and matching spoken name. Report missing paths and silent or misnamed landings separately. The outline also contains folders and other file types, so its total row count is informational. Keep the first attempt and its raw speech, including any failed landing.
5. **Refresh and the foreground rescan (plan 43 PR 19, #1333).** Use a scratch vault. With focus on a file row in the tree, drop a new note into the vault from the shell (`printf '# Dropped\n' > <vault>/dropped.md`); it is not in the tree yet. Open the palette (⇧⌘P) and type the full command name `Files: Refresh`. Verify that the selected result is **Files: Refresh** before pressing Return. If another result is selected, use the arrow keys to select the exact command. Alternatively, choose View ▸ Refresh Files. Expect exactly one line, **"Files refreshed. 1 new or changed, 0 removed."**, after VoiceOver has read the row focus returns to and with no "Scanning vault" line before it; `dropped.md` is in the tree and Quick Open. Repeat the same command with nothing new → **"Files refreshed. No changes."** Then switch to another app for more than 2 s, drop a second note, and come back → VoiceOver reads the window and the focused row, then **"Files refreshed. 1 new or changed, 0 removed."** once; come back again after another 2 s away with nothing changed (and 5 s since the last rescan) → silence. Throughout, the VO cursor and keyboard focus stay on the row they were on (probe: AXFocusedUIElement before and after). FAIL signs: a scan-progress line, two sentences, a sentence for an unchanged return, or focus moving off a row that still exists.
6. **The vault watcher (plan 43 PR 20c, #1267).** Use a scratch vault, Slate frontmost (a Watcher run never starts while Slate is in the background; the foreground rescan of step 5 covers that time), focus on a file row in the tree, and read what was heard from VoiceOver's speech log (§3, gotcha 7), not `last phrase`. Drop one note from the shell (`printf '# Watched\n' > <vault>/watched.md`) and touch nothing → within about 6 s (the watcher's quiet second, then 5 s after the last scan) `watched.md` is in the tree and Quick Open with no Refresh, and exactly one line is heard, **"Files refreshed. 1 new or changed, 0 removed."** More than a minute later, drop ten notes in one command (`for i in 0 1 2 3 4 5 6 7 8 9; do printf '# Burst\n' > <vault>/burst-$i.md; done`) → one line, **"Files refreshed. 10 new or changed, 0 removed."**, never one per file. Within the next minute drop one more note → it appears in the tree and nothing is heard (one watcher sentence a minute). With the palette open (⇧⌘P), drop a note → nothing is heard, and the note is listed once the palette closes. Type in the open note and save it (⌘S) → nothing is heard and no rescan runs (Slate's own writes are never a burst). Throughout, the VO cursor and keyboard focus stay on their row (probe: AXFocusedUIElement before and after). FAIL signs: a line per file of a burst, a second watcher line inside the minute, a line while the palette is open, a line after Slate's own save, a scan-progress line, or focus moving off a row that still exists.
7. **The change feed (plan 43 PR 21c, #1293).** Use a scratch vault and the `slate` CLI (`cargo build -p slate-cli`), and read what was heard from VoiceOver's speech log (§3, gotcha 7). Launch the bundle with the vault watcher off (`open -n --env SLATE_TEST_DISABLE_VAULT_WATCHER=1 <bundle>`), standing for a vault with no watch: with the watcher live, a Watcher run applies another session's change first, silently, and the Refresh then has nothing to count. With focus on a file row, have another Slate session change the vault from the shell — `printf 'from the CLI\n' | slate write <vault> from-cli.md --create`, `printf '# edited\n' | slate write <vault> alpha.md`, and `rm <vault>/gamma.md; slate open <vault>` (its scan prunes the note) — then **Files: Refresh** (View ▸ Refresh Files) → exactly one line, **"Files refreshed. 2 new or changed, 1 removed."**; `from-cli.md` is in the tree and Quick Open, `gamma.md` is gone, and an open clean `alpha.md` shows the edit. A second Refresh → **"Files refreshed. No changes."** Then drop 10,001 notes into a folder (`mkdir <vault>/bulk; for i in {0..10000}; do print n > <vault>/bulk/n-$i.md; done`), index them with `slate open <vault>`, and Refresh → **"Files refreshed. No changes found; changes from other Slate sessions were not counted."** (the window is over the 10,000-row limit). Finally quit, relaunch without the switch (the watcher live), and run `printf 'while active\n' | slate write <vault> while-active.md --create` → the note appears in the tree within a few seconds and nothing is heard (the owner's decision Q2: another session's change is spoken only by an explicit Refresh). Throughout, the VO cursor and keyboard focus stay on their row (probe: AXFocusedUIElement before and after). FAIL signs: "No changes" for another session's changes, a count heard twice, the ordinary sentence for the oversized window, any line for the `slate write` while Slate is active, a scan-progress line, or focus moving off a row that still exists.

### B — Read + heading navigation (M2)
1. Search-open `Heading depth test.md`; Tab once → **"Note content for Heading depth test.md. edit text Insertion at …"**; arrow through lines — each speaks its visual line.
2. Right-sidebar Outline tab → `vo-into` the list: rows speak **"Level N heading: <text>"** (#420 — the trait alone is not voiced for Button rows); activating one scrolls and announces **"Scrolled to <heading>."** (focus stays in the panel by design).
3. Baseline FAILs to re-check: entries do **not** speak "Level N" (trait-only, #414) and activation is silent.
4. **Lists in reading mode (G20, #1048).** Fixture: a note holding a three-level nested list, an ordered list starting at 3 and a task list (`- Alpha` / `  - Alpha one` / `    - Alpha one deep` / `  - Alpha two` / `- Bravo`, then `3. Third` … `5. Fifth`, then `- [ ] Open task` / `- [x] Done task`). ⇧⌘E for reading mode, walk the VO cursor to **"Reading view for <file>. scroll area"** and `vo-into`. Then:
   - VO-Right onto a list → **"content list"**; `vo-into` → **"In content list group (1 of 2)"**; VO-Right / VO-Left move item to item → **"Bravo group (2 of 2)"**, **"Alpha content list group (1 of 2)"** (an item that owns a nested list says so).
   - `vo-into` an item → **"In group (1 of 2) 2 items Alpha"**; VO-Right to its nested list → **"content list"**; `vo-into` → **"In content list group (1 of 2)"**; the third level → **"In content list group (1 of 1)"**; `vo-out` climbs back → **"Out of content list"**, **"Out of group (1 of 2)"**.
   - The ordered list reads the AUTHORED ordinal, never renumbered → **"4. Fourth group (2 of 3)"**, **"5. Fifth group (3 of 3)"**.
   - Task items → **"Mark complete button Open task group (1 of 2)"**, **"Mark incomplete selected button Done task group (2 of 2)"**; `vo-into` → **"Mark complete button"**; `vo-act` toggles it (probe: the line flips `- [ ]` → `- [x]` on disk) and the control re-reads **"Mark incomplete selected button"**; `vo-act` again restores the file.
   - FAIL signs: an item speaks **"list item, level N"** instead of its text (the retired value string is back), the ordinal reads 1, 2, 3 for an authored 3, 4, 5, or a nested list sits beside its item instead of inside it.
5. Known limits (recorded in G20): entering a list speaks the first item's position (**"group (1 of N)"**) but not its text until VO-Right / VO-Left; VoiceOver's web-only bookends (**"list 3 items"**, **"end of list"**) do not exist for a native tree; Find Next List (VO-⌘-X) and the rotor need real VO keys, which `scripts/vo.sh` never sends — check them by hand.

### C — Backlinks + outgoing links (M3)
1. Open a linked note (`Weekly ToDos.md`, `Index.md`, or `Linear algebra lecture 3.md`). Walk the left panel stack to **"Backlinks, N entries"**; entries: **"Backlink from <file>, context: <snippet>"**.
2. `vo-act` a backlink → content pane switches (probe: content-area AX label = "Note content for <target>."). Audible cue at baseline is only the outline live-region — listen for whether a target announce was added.
3. **"Outgoing links, N entries"** heading → expand if collapsed (`vo-act`) → entries: **"Link to <target>.md"**; the planted broken link in `Linear algebra lecture 3.md` must read **"Unresolved link: Linear algebra supplementary"**.

### D — Frontmatter properties, read (M4)
1. Open `Weekly ToDos.md`. Walk to **"Properties, 2 items"**.
2. Rows speak name + type + editability: **"<value> — Property title, text, editable"**; list property: **"Property notes, list, editable"** with **"item 1 of 2"** indexing.
3. The vault's YAML-trap line (a task-shaped string inside frontmatter) must appear here as a list item and **never** in any Tasks surface.

### E — Full-text search (M5)
1. From editor focus: `keys f cmd shift` → **"Search vault edit text"** + hint. (Vault search is ⇧⌘F since #874; bare ⌘F opens the note find bar — find-in-note. From the sidebar tabs, ⌘F focuses the editor first and still opens the find bar.)
2. Type `xyzzyplover` (planted ×3 in `Search bait.md`) → `wait-phrase "Search returned"` → **"Search returned N results."**
3. `key 125` (Down) from the field → the first row takes focus and VO reads it, once: **"<file>.md: …<snippet> button"** (the overlay posts nothing of its own on a focus move; #1412). Down again walks down the list (it holds on the last row), `key 126` (Up) walks back, and Up on the first row returns to the field (#1113, SD-1). Each move must speak its row exactly once; a repeated **"Search returned N results."** after a move is the #1412 regression. The three-Tab path still works when a query is present (Clear and Close buttons sit between field and list; Clear appears only with text). Both need Keyboard navigation on (System Settings ▸ Keyboard ▸ Keyboard navigation): a plain button takes focus only then (#1377).
4. Return **on the field** → in editing mode, the opened note's editor: **"Note content for <file>. edit text Line N …"**. Since #1472 mac posts no "Opened …" when that editor takes focus (the owner's call, 2026-10-18; contract 38, editor-focus navigation outcome). In reading mode → **"Opened <file>, line N: …"**.
5. The activation leaves keyboard focus in the opened note's editor at the hit's line (#1378; before, it stayed on the window and Tab once reached the editor). 2026-10-18, seven runs: focus and caret at the hit's line in all seven. Before the owner's call, VoiceOver was given **"Opened <file>, line N: …"** and then the editor's **"Note content for <file>. edit text Line N Insertion at beginning of word: …"**. With the speech queue logged (gotcha 7, two runs), the editor's phrase was heard whole and the announcement was stopped before any audio, so mac no longer posts it here. Not yet listened with the rule in place: the screen was locked. In three of the five earlier runs a lone **"T"** (the character at the caret) was queued about 2.5 s after the open, which would stop the editor's phrase there. Reopen the overlay (`keys f cmd shift`), then `key 53` (Esc) → the overlay closes and focus is back in the editor: **"Note content for <file>. edit text"** (#1113, SD-2).
6. Reopen, Down to a row, then `key 36 cmd` (⌘Return) → the row opens in a new tab, and the tab strip has one more tab (#1113, plan 41 D2). Its editor takes keyboard focus, so by the #1472 rule mac posts no **"Opened <file>, line N: …"** and VoiceOver reads the editor. This is expected from the rule and has not been listened to yet.
7. Reopen, empty the field (`keys a cmd`, `key 51`) → the idle state lists the recent searches; Down/Up and Tab/Shift-Tab walk them, and VO reads each once: **"Recent search: <query> button"** (#1412).

### F — Editing (M6) — baseline FAIL #409, re-run after fix
1. Open any note; focus editor by **mouse-click into the text area** (gotcha 4); `key 125 cmd` (end), type a sentinel, **verify it in the buffer via AX value**.
2. `keys s cmd` → expect **"Saved"** announcement; probe `grep <sentinel> <file>` on disk.
3. Also exercise: toolbar **"Save"** button; the save-state toolbar item (**"Saved. Editor matches the on-disk file."** vs unsaved); switch-away-and-back (unsaved changes must not silently vanish); external-edit conflict (touch the file externally, then save → typed conflict dialog, default Cancel).
4. Baseline: buffer verified, then **no write, no announcement, no error** via both paths; switching notes discarded the edit. Toggle/property/template writes prove the session write path is healthy — the regression is the editor pipeline.
5. **Span semantics (#1224, plan 43 PR 17).** Open a note with a heading, a wikilink, a link, an embed and a quote (`crates/slate-core/tests/fixtures/markdown/editor_semantics.md` carries all sixteen span kinds); focus the editor with AX `AXFocused` on the text area (gotcha 4) and confirm **"Note content for <file>. edit text Line 1 Insertion at beginning of text. …"**. If VO stays on another element, reselect the note's Files row and focus again; `perform command "move voiceover cursor to keyboard focus"` does not pull it in.
6. Arrow onto a heading line: VO reads the source (**"## Heading two"**); there is no NVDA-style "heading level 2" — AppKit has no text-range heading attribute (G29's platform limit). The level travels as the custom text attribute **"Heading 2"**, read with the text attributes (VO-T). `last phrase` records neither VO-T's output nor the link description, so confirm both by ear: on a wikilink, link, embed or image VoiceOver marks the link (verbosity "When encountering a link/attachment", default Speak).
7. VO-Command-L from the top (`tell commander to perform command "find next link"`): **"[[Target note]]"**, **"[link](https://example.com)"**, **"![[Target note]]"**, **"[quoted link](https://example.org/quote)"**, then **"Link not found"** — every wikilink, link, embed and image in document order. Since #1431 tags and citations are links too and are found in their places (**"#project"**, **"[@smith2020]"**).
8. VO-U (`perform command "rotor"`), Right past "Window Spots", "Content Chooser" and "Misspelled" to the links menu: **"On item [[Target note]]"**, then Down lists the rest in order. Esc returns to the editor at the same place.
9. Probe, speech or not: `AXAttributedStringForRange` over the text area carries `AXLink` (an AXLink element named by the link's text) on exactly the link runs and `AXCustom` on the styled runs (`["Heading 2"]`, `["Quote"]`, `["Wikilink"]`, `["Quote", "Link"]` for a link in a quote, `["Tag"]`, `["Citation"]`); `AXCustomRotors` is one rotor, `AXRotorLabel = Link`. Each AXLink element lists `AXPress` (#1431), tags and citations included.
10. **Activate at cursor (#1431), PASS 2026-10-17.** Scratch note: `[[Target note]]`, `#project`, `[@smith2020]`, a `- [ ]` task and a line of plain prose. Place the caret with AX `AXSelectedTextRange`; `key 36 cmd` is ⌘↩.
    - Caret in the wikilink, ⌘↩: the target opens in the current tab. The editor stays on screen while the note loads and keeps keyboard focus, with the caret at the note's start (`EditorFocusReturnTests`). Since the owner's call (2026-10-18), mac posts no **"Opened Target note.md."** when that editor takes focus. VoiceOver reads the editor: **"Note content for Target note.md. edit text Line 1 Insertion at beginning of text. # Target note"**. Not yet listened with the rule in place: the screen was locked when it landed (2026-10-18, 13:43). The evidence for the call, from five runs with the speech queue logged (gotcha 7): focus was in the editor with the caret at 0 in all five, and the phrase VoiceOver spoke whole was that editor's read. The outcome, given first, was stopped 9–14 ms in every run by VoiceOver's own re-read of the editor when its text is swapped; the previous note's line (**"A wikilink to [[Target note]] in "**) comes in between in three of the five and is stopped too. Without the value-change notification after the swap, the previous note's line was the phrase VoiceOver finished (two of two logged runs). Posting the editor's focused-element notification 600 or 1500 ms later, or cycling first responder, did not keep the announcement: VoiceOver re-reads the kept editor on the swap either way. Before #1472, VoiceOver said "Note content pane group" and focus went to the tab strip's All tabs button.
    - From the top, VO-Command-L reaches **"[[Target note]]"** and moves the insertion point to the link's start. VoiceOver then says the text area's actions are available, with Show Writing Tools in the action menu. VO-Space (`perform action`) → the same open. Since #1472 VoiceOver reads the opened note's editor, and mac posts no **"Opened Target note.md."** (expected from the rule; not listened since). The 2026-10-17 pass heard **"Opened Target note.md."** and **"Outline, 1 heading."** here.
    - Why VO-Space presses the text area, not the link run: with the insertion point inside a link, tag, citation or embed, the text area's actions are `AXShowMenu`, `AXShowWritingTools`, `AXPress`. On plain prose they are only `AXShowMenu`, `AXShowWritingTools`, so VO-Space shows Writing Tools as before.
    - `#project` (⌘↩ or VO-Space) → **"2 results."**, and the Files filter holds `#project`.
    - `[@smith2020]` → the citation popover; focus lands on Close: **"Close the expanded citation."** Since #1472 Escape closes it back into the editor, with the caret at the citation: **"Note content for Activate check.md. edit text Line 8 Insertion on word: smith2020] , between characters: m and i …"** (2026-10-18, six of six runs, caret back inside `[@sm|ith2020]`). Before, focus went to the Note content pane.
    - Caret on the task line, ⌘↩ → **"Task completed."** and the file reads `- [x]`. Again → **"Task reopened."** and the file reads `- [ ]`.
    - Plain prose, ⌘↩ → **"Nothing to activate at cursor."**
    - The palette (`keys p cmd shift`), "Activate at Cursor", Return → **"1 command matching "Activate at Cursor""**, then the activation at the caret (**"Showing Target note.md."** for the wikilink).
    - Edit ▸ Activate at Cursor shows ⌘↩ (`AXMenuItemCmdVirtualKey` 36). It is enabled with the editor focused and disabled with the Files filter field focused, so ⌘↩ in Quick Open still opens the row in a new tab ("tab 2 of 2").

### G — Tasks (M7)
1. Open `Weekly ToDos.md`; walk to **"Tasks, N open of M tasks"**; rows: **"Open. Submit grant. Due 2026-06-01. Priority high. Repeats every year. Open task."**
2. Vault-wide: `keys r cmd` → **"N tasks shown"**; filter chips **"All, N tasks selected button"**, "Due today", "Overdue", "This week"; rows prefixed by source file.
3. Toggle: snapshot file → `vo-act` a **"Mark complete button"** → diff shows `- [ ]` → `- [x]` on that line. Restore after.
4. Anti-probes: the fence-trap and YAML-trap task strings (see vault README) never appear; `[/]` and `[-]` statuses — baseline reads both as "Open task" (tester question, #414).

### H — Templates (M8)
1. `keys n cmd shift` → picker rows speak name + first line: **"daily-note. # {{date:YYYY-MM-DD}}. button"**, **"meeting-note. # {{prompt:Topic}} — {{date}}. button"**.
2. `vo-act` meeting-note → prompt sheet, VO lands on **"Topic edit text"**; fill; Tab → **"Attendees edit text"**; fill; Tab to **"Next button"**, Space.
3. Name field (**"New note name edit text"**, default preselected) → type name → Tab past Cancel to **"Create button"**, Space.
4. Probes: file exists with prompts + `{{date}}` substituted and no literal `{{…}}` left; baseline gaps to re-check: no **"Created <file> from <template>"** announcement, and insertion point lands at end-of-text instead of the template's `{{cursor}}` (#414).

### I — Property editing (M9)
1. On a note without frontmatter, walk to **"Add property button"**, `vo-act` → sheet: **"Property key edit text"** + **"Property type pop up button"** → key in a name, Tab to **"Add button"**, Space → **"Property <key> updated."** + disk gains the YAML block.
2. Edit: `vo-act` the row (**"Property <key>, text, editable edit text"**), type value, Return → disk shows `<key>: <value>`.
3. Delete: row's **"Delete property <key> button"** → dialog speaks **"Delete property `<key>`? …"** with VO landing on **"Cancel button"** (default) → move to **"Delete button"**, `vo-act` → **"Property <key> deleted."** + frontmatter gone from disk.

### J — Embeds (M10)
1. Open `Linear algebra lecture 3.md`; walk to **"Embeds, 1 entry"** → **"Embedded note: learning/Linear algebra lecture 2.md"** disclosure with the embedded content readable inside and **"Jump to source: <path> button"**.
2. `Apple pie.md` exercises all three forms: whole-note (resolves), block-ref `#^method-step-2` (baseline FAIL: **"Unresolved embed: … The heading wasn't found"** — #413), markdown image (baseline FAIL: alt text dropped, only `AXHelp="Embedded image: pie.svg"` — #414).
3. Cmd+E preview: park the caret inside `![[…]]` with `swift scripts/ax-set-caret.swift SlateMac "![[<target>]]" 5` (§4 — System Events CANNOT set the caret; the 2026-06-10 "always No embed at cursor" finding (#412) was this harness trap, not an app bug: the caret was still at end-of-document). With the caret genuinely inside the embed, `keys e cmd` must open the preview popover — VO speaks its accessibility label **"Embed preview for <target>, source line N."** (the visual header reads "Preview for `<target>`" but VO announces the AX label; `wait-phrase "Embed preview for"` is the correct match). **"No embed at cursor."** is correct only when the *insertion point* is genuinely outside every embed — note that reading a line with the VO cursor does NOT move the insertion point, so Cmd+E after a VO-cursor-only walk truthfully reports no embed. Markdown images (`![alt](src)`) are out of Cmd+E scope by design — the fallback announcement on an image line is correct behavior (pinned by `EmbedPreviewCmdEIntegrationTests`).

### K — Math / code / Mermaid (M11) — baseline FAIL #410, re-run after wiring
1. `Math sampler.md`: caret onto the display-math line — must speak MathCAT speech ("the sum from i equals 0 to n…"), **not** raw `$$\sum_{i=0}^{n}…$$` (baseline: raw).
2. `Code cookbook.md`: crossing a fence must produce **"Code block, <language>, N lines"** (baseline: raw "```go").
3. `Mermaid sampler.md`: diagram must speak a structured description ("Flowchart with N nodes…") (baseline: raw "```mermaid").
4. The planted malformed `$\frac{a$` must fail gracefully (typed render status, no crash).

### L — Citations + bibliography (M12) — baseline FAIL #411 (config), re-run after contract decision
1. Precondition: citation config reachable by the app (baseline mismatch: app reads `.slate/prefs.json`; vault ships root `slate.json` → nothing loads).
2. Open `AI for accessibility — short reflection.md` (3 cites). Citations sidebar tab rows: **"Citation: <key>"**; expanding must yield field-level nodes (title/authors/year) — baseline: **"Unresolved citation: kane2020atai."** for a key present in `library.bib`.
3. Toolbar **"Citation Summary"** → sheet speaks **"This note has N citations referencing M unique sources."** (works at baseline) + **"Walk through citations button"**.
4. Bibliography tab: entries with per-field content (baseline: empty). The planted `[@notinbib2099]` must read as unresolved even after the fix.

### Q — Command palette (M17)
1. `keys p cmd shift` → VO lands in **"Search commands edit text"** with hint **"Arrow up and down to move selection. Return runs the selected command."**
2. Type a filter → live region **"N command(s) matching \"<filter>\""**; rows (via VO cursor) speak **"<command>, <hotkey> … button"** with per-command hints; section headings ("Navigation").
3. Home / End (`key 115` / `key 119`) move the selection to the first / last row and Page Up / Page Down (`key 116` / `key 121`; fn+↑ / fn+↓ on an Apple keyboard) move it ten rows, stopping at the ends; each move speaks **"Selected: <command>"** (#1105).
4. Return invokes the selection (observable effect, e.g. **"N tasks shown"**); Esc closes and announces focus restore to the prior responder.

### U — Workspace shell: tabs, splits, modes, properties, leaves, file management (Milestones U1–U5)

Scripted end-to-end path per u5_spec §U5-4. Fixture: the demo vault plus one
note containing every block kind (headings/list/task/code/math/mermaid/embed/
citation/wikilink — `reading-fixture.md`; create it from the U3-1 test fixture
if the vault lacks one). **2026-07 baseline column**: `auto-PASS` rows were
verified by the automated suites (the utterance string is pinned by a unit
test); `pending` rows need the human VO pass — every FAIL becomes an `audit`
issue; the milestone does not close with an open FAIL.

| # | Step | Expected utterance / outcome | Baseline 2026-07 |
|---|---|---|---|
| U1 | Open vault → tree: expand two folder levels (→ key) | Folder rows: **"<name>, expanded/collapsed, N items, level N"**; → expands, ← collapses (onMoveCommand mapping) | pending |
| U2 | Open note (Return) → ⌘-click a second note → tab strip | **"Showing <file>."** then tab items: **"<name>, tab 2 of 2, selected"**; dirty tab appends **", edited"** | pending |
| U3 | Reorder tab (⌃⌘→) → ⌘1/⌘2 direct select | Reorder announces the new position; ⌘N selects + **"Showing <file>."** | pending |
| U4 | Split right (⌘\) → ⌘⌥arrows across panes → resize (⌘⌥+/-) | **"Split. Editor pane 2 of 2, <title>."** · moves announce **"Editor pane N of M, <title>."** · resize: **"Pane resized, N percent."** | pending |
| U5 | ⌘⌥← from leftmost pane → tree; ⌘⌥→ back; ⌘⌥→ from rightmost → leaf; ⌘⌥← back | **"Files."** → **"Editor pane …"** → **"<leaf> panel."** → same pane returns (anchor); Tab-into-tree then ⌘⌥→ also returns (passive region mirror) | pending |
| U6 | Reading mode (⌘⇧E) on the fixture note → continuous read (VO+A) | **"Reading mode."**; continuous read flows: headings speak as headings (rotor VO+H walks document order), lists as **"content list"** with **"(n of m)"** on every item and nested lists inside their item (G20, §B.4), task rows expose **"Mark complete/incomplete"** buttons, code/math/mermaid speak their existing panel contracts, thematic break silent | pending |
| U7 | Activate a wikilink in reading mode → land per open rules; activate an internal markdown link | **"Opened <file>."** (+ unresolved links announce **"<target> is unresolved. Cannot open."**, never silent) | PASS 2026-10-17 (#1421): VO cursor word by word onto the link, then VO-Space (`perform action`). A paragraph's wikilink and a list item's open the target with no system alert (**"Showing List fixture.md."**, then **"Reading view for List fixture.md. scroll area"**; the earlier high-priority "Opened …" was not captured, superseded as gotcha 3 describes); an internal markdown link `[…](md-target.md)` opens its target (**"Reading view for md-target.md. scroll area 1 updated item"**); an unresolved wikilink says **"Missing note is unresolved. Cannot open."**; an https link opens the default browser. Before #1421 VO-Space on a link handed `slate-wiki://…` to LaunchServices ("There is no application set to open the URL …"). Re-run U7 on every macOS release and on any change to the SDK the app's binary records: the fix relies on AppKit's text-link press opening its URL through `NSWorkspace` (`ReadingLinkSystemOpen`), which no XCTest can send, and a binary recording SDK 27 gets SwiftUI's own text, whose links have no press (#1460). |
| U8 | Toggle a task in reading mode (buffer clean) | Checkbox toggles; disabled-while-dirty carries the hint **"Save the note first…"** | pending |
| U9 | Properties: edit a text property → add one → show source (⌘⇧D) → apply a YAML edit | **"Property <key> updated."** · sheet flow per M4 · **"Showing source"** value on the toggle · apply: **"Properties updated."**; malformed YAML: inline error spoken, nothing written | pending |
| U10 | Scripted external edit → apply YAML → conflict alert → Keep Mine | The property-conflict alert (three buttons) with focus returned to the toggle on resolve | pending |
| U11 | Leaves: rail arrows across all 10 → each leaf announces + renders | **"<leaf> panel."** per switch; rail is ONE Tab stop (single-focus-stop) | pending |
| U12 | File management: new folder → rename (inline) → move (picker) → delete. **Delete branches (#860):** files/empty folders direct; a NON-EMPTY folder stages "Delete folder …?" (Move to Trash destructive / Cancel; Escape = nothing deleted; focus returns to the tree on both buttons) | **"Created folder <name>."** · **"Renamed <old> to <new>."** (+ **", updated links in N notes."** when inbound links exist) · **"Moved <name> to <folder>."** · **"Moved <name> to Trash."**; focus per U2-6 (create→new row, delete→sibling) | pending |
| U12b | Tree power keys (#850/#853): type a filename prefix → selection announces (folder landings: **"Selected: <name>, folder"**); F2 on a selected row → rename field focused; Duplicate → **"Duplicated <src> as <copy>."** with selection on the copy | pending |
| U6b | Code block Copy button (#854): VO reads **"Copy code button"** + hint; activation announces **"Code copied."**; pasteboard holds the plain source (context-menu path unchanged) | pending |
| U9b | Date property (#857): conforming value exposes a date picker (**"<key> date picker"**); picking commits + **"Property <key> updated."**; a malformed stored value stays a text field and round-trips verbatim | pending |
| U9c | Spell check (#855): Edit ▸ Check Spelling While Typing toggles squiggles live in the editor (checkmark reflects state; the native context-menu item routes to the same pref); the YAML source editor never spell-checks | pending |
| U13 | Verify a wikilink to the moved/renamed file still resolves (open the citer) | Link opens the moved target (**referential stability** — the U2-3 invariant, census-guaranteed) | auto-PASS (censuses; spot-check live) |
| U14 | Quit → relaunch → layout + per-tab modes restored; externally-deleted tabbed file | Same panes/tabs/modes (workspace.json v1); deleted file's tab shows the error pane, never silent | pending |
| U15 | Dynamic Type XXL over U1–U14 surfaces | No truncation/clip; properties header scrolls internally; tab strip scrolls horizontally | pending |
| U16 | Reduce Motion pass | Mode/leaf swaps are instant (no animation exists — inherently safe); scroll routing jumps respect the setting | auto-PASS (structural: swaps are unanimated `if` mounts) |
| U17 | Keyboard-only pass: complete U1–U14 with no pointer | Every step completes; no focus limbo (the U4-4 no-trap tests are the structural guarantee; this is the live confirmation) | pending |
| U18 | macOS 26 only: Liquid Glass visual check — tab strip / leaf rail / utility bar in BOTH appearances | Glass renders legibly over bleed-through content (esp. the tab strip); <26 fallback is byte-identical tokens (no check needed) | pending |

**Known chatter items to adjudicate during the pass** (from U4-4 review; fix as
`audit` issues only if they read as noise in practice): same-pane terminal
return re-announces "Editor pane N of M"; empty-vault tree entry is a silent
no-op (⌘⌥→ still exits).

## 7. Reporting

Per milestone: PASS / PARTIAL / FAIL + the quoted utterances + disk probes. File findings as `audit`-labeled issues; one issue per root cause, umbrella for announcement-polish items. Re-run only the FAIL/PARTIAL paths after fixes land, plus A (smoke) — full sweep per release.

**Baseline (2026-06-10, main @ 798d536):** 7 PASS (A, C, D, E, G, I, Q) · 3 PARTIAL (B, H, J) · 3 FAIL (F, K, L). Filed: [#409](https://github.com/coryj627/slate/issues/409) editor save silent data loss · [#410](https://github.com/coryj627/slate/issues/410) K surfaces unwired · [#411](https://github.com/coryj627/slate/issues/411) citation config contract · [#412](https://github.com/coryj627/slate/issues/412) Cmd+E dead · [#413](https://github.com/coryj627/slate/issues/413) `#^` block-refs · [#414](https://github.com/coryj627/slate/issues/414) announcement/focus umbrella.
