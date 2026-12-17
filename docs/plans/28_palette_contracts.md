# W5-1 — Command palette, the chord table, and the drift tests (#741): contracts

Scope (spec §W5-1): the command palette over core ranking; the **command
registration bridge** that gives the palette something to rank; one
declarative mac-chord → Windows-chord table as the single source of truth
for menu accelerators, palette display, spoken hotkeys (W7-3) and help
docs; and Windows twins of the command-drift tests. Written BEFORE
implementation per `24_red_team_protocol.md` §0. The divergence (PD) and
accepted-risk (PR) registers are deliberate owner-recorded decisions and
are **off-limits for review re-litigation** — a reviewer may report that
an entry is factually wrong, not that the trade-off should be re-made.

Contract numbering is per-wave. "P7" here is unrelated to any other
document's contract 7.

## The finding that shapes this issue

The issue text says "palette over the core registry". **There is no
registry.** `apps/slate-windows/src` contains zero `slate.*` id literals;
`CommandRegistry` and `CommandAction` are generated into the binding
(`SlateUniffi/generated/slate_uniffi.cs:9024`, `:8682`) and referenced only
by test censuses under synthetic `census.*` ids. The app's 125
user-invokable command objects — 121 `ICommand` properties across 11 files
plus 4 static `RoutedCommand`s in `Grids/AccessibleDataGrid.cs:71-85` — are
wired directly to XAML `KeyBinding`s, menu `Command=` bindings, and
code-behind handlers.

So the registration bridge (P2–P4) is a **prerequisite phase**, not a
detail of the overlay. The palette, the registration-forward drift test,
and the chord table all assert against a registry that this issue must
first populate.

## Contracts

**P1 — Core ranks, the host renders.** `palette_sections(commands, query,
recent_ids, sidebar_pinned_order)` owns ranking, match ranges, section
membership, section order, section titles, Recent blending, and Sidebar
catalog placement. The host re-implements none of it. Three specific
prohibitions, each with a live failure mode:

- **Section order is not enum order.** `SECTION_ORDER`
  (`crates/slate-core/src/palette.rs:86-99`) is File, Navigation, View,
  Vault, Editor, **Canvas, Bases, Graph, Sidebar**, Tasks, Settings,
  Plugins; the generated `CommandSection` enum declares the four middle
  ones after Plugins. The host renders the returned array **in the order
  returned** and never sorts by enum value.
  *Amended 2026-11-24 (plan 47 CB-34, #1834; the owner's CD23,
  2026-11-16):* that is the order for an empty query, after Recent. For a
  typed query core returns the rows in best-match order: a row whose
  whole label is the query, then one whose name after the label's first
  ": " is the query, then the higher score, then a label match before a
  hint-only match, then the declared section, then the id. "Is the query"
  compares the matcher's grapheme keys, and a label's one trailing `…`
  may be left off. Sections come in the order of their best row, and two
  sections whose best rows tie keep the declared order. The first row is
  the best match, so a typed command name puts that command first.
- **`PaletteRow.Score` is not a display order.** It exists so a host can
  identify the strongest match overall without re-scoring. It has exactly
  two legitimate consumers: the filter count and a strongest-match
  assertion. Sorting the rendered list by it desynchronises navigation
  from what the user sees.
  *Amended 2026-11-24 (CB-34):* the score is now the fuzzy part of the
  ranking only. The strongest match is the first row core returns, which
  can differ from the highest score: an exact name comes before a longer
  label with the same prefix score, and a name after the label's first
  ": " that is the query comes before any higher score. So no host
  derives the strongest match from the score; since CB-34 no Windows code
  reads it, and the Mac's `filteredCommands` still orders by it for its
  count and one integration test (#1954).
- **`PaletteSection.Title` is canonical copy**, rendered verbatim. The
  host never maps a `CommandSection` to a heading string.

**P2 — One registry, host-owned, checked at registration.** The app holds
exactly one `CommandRegistry` for its lifetime. `Register` returns `true`
when it **replaced** an existing id — the Rust doc calls silent override of
a `slate.*` id a privilege-escalation footgun and requires the caller to
reject conflicts at the registration site. The bridge therefore treats a
`true` return as a fatal registration conflict (fail fast at startup, not a
log line), and a unit fact proves a duplicate id throws.

**P3 — The declared id catalog is the stability contract.** A C# catalog
of `slate.*` ids — the twin of mac's `SlateCommandID` — is the authored
list; the registry is what the app actually holds. Ids are **byte-identical
to mac's** for every capability that exists on both platforms; a
Windows-only capability takes a new id under the same namespace scheme.
Labels, accessibility hints, and sections are supplied at registration and
match mac's for shared capabilities, because they are what the palette
ranks and displays.

**P4 — The snapshot rule.** The palette calls `Registry.List()` **once, on
open**, and ranks that array for its entire lifetime; the recents id list is
snapshotted at the same moment. Neither refreshes while the palette is
open — a command invoked in this session does not appear under Recent until
the next open. `List()` sorts and clones every command, so a per-keystroke
call is also a performance defect.

**P5 — The overlay is the Quick Open shape, never a `Popup`.** A WPF
`Popup` is a separate HWND whose UIA subtree is a sibling window
(`MainWindow.xaml:2098-2105`). The palette is an in-window overlay built on
the W1-4 Quick Open precedent, which already solves what the palette needs:
three-layer modality (shell roots and menu disabled by `DataTrigger`, plus a
full-window hit-test scrim), `FocusManager.IsFocusScope`,
`TabNavigation="Cycle"`, `AutomationProperties.IsDialog="True"`, and a
shell-shortcut swallow list so chords do not fire underneath the open
overlay. `Visibility` binds through
`RelativeSource={RelativeSource AncestorType=Window}` — binding it on the
same element that overrides `DataContext` resolves against the wrong
context and sticks at `FallbackValue=Collapsed` forever, which shipped
twice before (W4-5, W4-6).
*Note 2026-10-30 (plan 44 WB-22, #1112):* the find-in-note bar honours P5
by being no overlay at all: a non-modal landmark (`AutomationLandmarkGrid`
"Find in note") in a row of the note's own tab content, never a `Popup`,
with no `IsDialog`, no focus scope and no swallow list; the shell's chords
stay live beside it.

**P6 — One accessible name per row; bolding is presentation only.**
`MatchSpan` carries **UTF-8 byte offsets** into the label
(`palette.rs:49-51`); C# strings index UTF-16. Conversion happens at
exactly one place (PINV-6). The row exposes ONE
`AutomationProperties.Name` — `label`, or `"{label}, {spoken chord}"` when
the command has a chord. The bolded runs, the chord text, and the
unavailability caption are all presentation-only
(`AutomationPresentationTextBlock`, or `AccessibilityView="Raw"`); none
becomes a separate UIA stop. Rows are hosted on elements that **have** a
peer — a bare `Panel` or `Border` gets none and the composed name is
silently dropped (`AutomationLandmark.cs:10-14, 28-31`). An empty
`LabelMatchSpans` on a non-empty query is a hint-only match: render the
label fully unbolded, never bold-everything, never hide the row.

**P7 — The keyboard model.** `displayOrder` is one flat cycle over
`sections.flatMap(rows)`. Section headers are headings, not selection
stops. Down from the last row wraps to the first and Up from the first
wraps to the last; from no selection, Down lands on the first row and Up on
the last. Enter invokes; bare Escape closes; modified arrows pass through
(VoiceOver/NVDA navigation keys must reach the AT). Selection is
**preserved** when the selected id survives a query change, snaps to the
first row only when it vanished or was null, and becomes **null** on zero
matches. WPF's `ListBox` defaults — no wrap, focusable group headers,
reset-to-index-0 on `ItemsSource` change — are all wrong here and must be
overridden. Home/End/Page keys: see PD-1, retired by #1105 (PR #1383),
so both hosts handle them alike.
*Amended 2026-11-24 (plan 47 CB-34, #1834; the owner's CD23, 2026-11-16,
"an untouched selection follows the first row").* Whether a selection
survives a query change now depends on who placed it. **The reader's**:
moved with the arrows, Home, End, Page Up or Page Down, a key inside the
list or a UIA select through the list; a pointer press on a row, with
either button, the row already selected included; or a row that takes
the keys inside the list when it is not already the selection (the list
has no letter search, so a letter typed with the keys on a row moves
nothing). A row Tab lands on that is already the selection stays the palette's, and
a focus restored with no element losing it moves nothing. It is kept
while its row survives, and
when a query removes it the selection goes to the first row and is the
palette's. **The palette's**: the open's first row, a re-open's, and every
selection a publication makes. It follows the first row at each
publication. **A seed**: the current choice when a list of choices opens,
kept at the first publication that still has it and then the palette's,
and turned into the palette's by any query change before that. Esc back
from a list of choices restores the command's row with the origin it had
when Enter was pressed on it. Zero matches still make the selection
null. Until a re-open's first publication, the rows on screen are the
previous query's, and a reader's move does nothing, as it does on a fresh
open with no rows yet; a failed rank ends that gap (T4). This is the
Windows rule; the Mac keeps the rule above until #1954's line for #1834
lands.

**P8 — Unavailable commands are shown, selectable, and refused at the
gate.** An unavailable command keeps its row, keeps its place in the
selection cycle, and remains arrow-reachable; only activation is blocked.
`IsEnabled="False"` is **forbidden on the row** — it removes the element
from keyboard navigation and from the UIA tree, which is the opposite of
the contract. The reason is surfaced three ways: a visible caption, the
row's `HelpText`, and appended to the selection announcement. One
availability resolver serves the row state, the announcement, and the
Enter gate, so those three cannot disagree, and it is re-evaluated at
invoke time rather than trusted from render time.

**P9 — Invocation ordering.** Exactly: (1) restore focus to the palette's
search field, unconditionally, **before** any availability check; (2) if a
disabled reason applies, announce it and **return without reaching the
registry**; (3) invoke through `CommandRegistry.InvokeById`; (4) **on
success only**, record the recents transition, **then** dismiss. Every
non-success outcome — `ActionFailed`, `UnknownId`, unavailable — leaves the
palette **open** while a High-priority announcement plays. A `finally`-block
dismissal breaks this.

**P10 — Announcements are canonical, and their triggers are the contract.**
Six events, rendered by core, never composed in C#:
`CommandPaletteNeedsVault`, `PaletteCommandSelected`, `PaletteFilterCount`,
`PaletteCommandFailed`, `PaletteCommandNotFound`,
`PaletteCommandUnavailable`. Trigger rules that are easy to get wrong:

- `PaletteFilterCount` speaks **once for the latest non-empty query** after
  a **150 ms trailing window** (the search overlay's shape; amended with
  contract 38 D-5 after the #1234 review): every keystroke reopens the
  window, an empty query closes it with nothing to say (opening the palette
  announces nothing), and a count whose palette closed meanwhile is dropped.
  It posts at Medium, which contract 38 D-1 queues rather than coalesces;
  raising it to `ImportantMostRecent` produces interrupted mid-word garbage
  at typing speed, and a per-keystroke Medium count queued a trail of stale
  counts, which is why the window exists.
  **Amended at the W7-7 wave close (2026-09-30, owner decision): the count
  is spoken only after all queued input has been dispatched.** It was
  posted at Normal priority, and a posted message is dispatched before OS
  input the user has already typed, so "every keystroke reopens the window"
  failed for a keystroke the dispatcher had not yet taken: under NVDA the
  "s" publication (178 rows) settled in about 200 ms, past the window, and
  the count for "s" was spoken before the rest of "split" was typed in
  (`Palette_TypingAnnouncesOnlyTheFinalCountAndSelection`, ten of ten local
  runs). Once its window has run out the count is posted at Background
  priority, below input: a keystroke already typed reopens the window
  first, and an Escape or Enter already typed closes the palette first —
  the dismissal cancels the window, so the count says nothing afterwards,
  and a count owed across a failed command is spoken once, after the
  failure. `TheCountWaitsForTheKeysAlreadyQueuedAheadOfIt` posts the count,
  then queues each of those keys behind it through the dispatcher at input
  priority, as a key already typed waits, before anything runs; with the
  count posted at Normal priority, as before, all four of its rows fail.
  The journey witnesses the same order under NVDA with real keystrokes.
- `PaletteCommandSelected` is **suppressed for the first selection change
  after open** — the initial row is not announced before any user action.
  *Amended 2026-11-24 (plan 47 CB-34, #1834). The owner, 2026-11-23,
  verbatim: "Silent follows (Recommended)".* A selection the palette
  moves is never announced at a publication. A publication announces one
  selection only when a query removed the reader's row: the replacement,
  the first row, once, before the count (R-11). The reader's own moves
  are announced as before, except a pointer press on a row and a row
  that takes the keys inside the list, which are silent because the
  screen reader speaks the row the keys land on (heard under NVDA on
  2026-11-24: a click names the clicked row by its focus). The
  first-selection suppression above ends at Esc back from a list of
  choices and at a failed rank, so a reader's replacement or move after
  either is said. Esc
  back from a list of choices still names its row, and a list of choices
  still opens with its current choice spoken.
- `PaletteCommandUnavailable` renders the reason **verbatim, with no
  prefix**. The row already displays that sentence; composing
  `"Unavailable: {reason}"` host-side makes the AT say it twice, differently.
- An `ActionFailed` whose message equals the structural-busy reason routes
  to `PaletteCommandUnavailable`, not `PaletteCommandFailed`.

The palette posts through the existing injected `Action<A11yEvent>` —
`AccessibilityNotificationDispatcher` is "one canonical funnel" and its
shared `ActivityId` is what makes successive announcements coalesce. A
second dispatcher instance is a defect.

**P11 — Recents persistence.** Global, device-local, never per-vault:
`%LOCALAPPDATA%\Slate\command-palette-recents.json`, the same v1 byte
format core encodes (pretty JSON array, 2-space indent). The host owns only
the path and the I/O; **core owns every state transition** — the LRU goes
through `PaletteRecentsAdd`, not a hand-rolled C# list operation. Reads are
**bounded**: open once and read `maxFileBytes + 1` bytes rather than
stat-then-read (TOCTOU), where the guard is `>` — a file of exactly 65536
bytes is accepted and 65537 is refused **before** decoding, even when its
JSON is valid. Writes are atomic (temp file + replace); a plain truncating
write can tear and silently decode as empty.

**P12 — The chord table is the single source of truth.** One checked-in
declarative table maps command id → mac chord → Windows chord → Windows
spoken string, and is the **only** place a Windows chord string is
authored. Menu `InputGestureText`, palette display strings, W7-3 spoken
hotkeys, and (in W8-6) the help-doc chord tables all read from it. Its
required coverage is every chord the app actually delivers — which at the
start of this issue was roughly triple what `chords.json` recorded (35
chords on `main`); see PR-3. Two rules the current
data lacks:

- **Modifier mapping is declared, not improvised.** ⌘→Ctrl and ⌥→Alt are
  decision 12. ⌃ has no stated rule and today maps two different ways
  (⌃⌘[ → Ctrl+Alt+[, but ⌃1 → Ctrl+1); the table states the rule it
  follows and marks every deviation as a recorded divergence with a reason.
- **Spoken strings are walked over the Windows chord, not substituted into
  the mac one.** Token order inverts: `⇧⌘O` speaks "Shift Command O" while
  `Ctrl+Shift+O` speaks "Control Shift O". `windowsSpoken` today has zero
  producers and zero consumers — 35 hand-authored literals — so W5-1 ships
  the producer and a fact that every table row's spoken string matches it.

**P13 — The drift tests.** Three Windows twins, all in CI:

- **(a) Registration-forward.** The declared id catalog (P3) and the live
  registry hold the same set, in both directions, and every registered
  command is reachable through the palette. Allow-lists carry a mandatory
  reason and are checked for **staleness in both directions** — mac's
  tests assert that an allow-list entry with no live counterpart is itself
  a failure, which is what makes them non-bypassable, and the twin adopts
  it.
- **(b) Menu-scrape-reverse.** `MainWindow.xaml` is purely static — nothing
  in production code mutates the menu — so the twin parses the XAML with
  `XDocument` and needs no app launch. Every menu item is backed by a
  registry command, and every `InputGestureText` string agrees with the
  chord table. Note that mac gets display and delivery from one
  `keyboardShortcut(...)` construct while Windows separates them, so the
  twin asserts **both** directions and their agreement; three menu leaves
  are not command-backed today and need explicit dispositions (PR-4).
- **(c) Chord-table drift.** Every chord the app delivers appears in the
  table, and every table row corresponds to a live binding. Per the owner's
  2026-08-13 call, the `docs/help/` per-platform chord tables and their
  drift test remain with **#756 (W8-6)**, which owns docs wholesale;
  authoring Windows chord tables for canvas and graph before W6 ships those
  surfaces would document surfaces that do not exist.

**P14 — Host copy is verbatim and inventoried.** Three host-composed
strings, absent from core's vocabulary, transcribed exactly — including the
deliberate asymmetry that the visible no-matches line quotes the query while
its accessible name does not:

- empty registry: "No commands available" / "Open a vault to access the palette."
- no matches: "No matches" / "No command matches \"{query}\". Try fewer letters or a different word."
- accessible name for no matches: "No command matches {query}. Try fewer letters or a different word."

The needs-vault case is **not** an empty state: the palette does not open at
all, and the flag must never be set without a vault or the next vault open
auto-presents an empty palette.

## Invariants

- **PINV-1 — No announcement text is composed in C#.** Every spoken string
  comes from `A11yRender` or from `palette_sections`. New host-composed
  copy requires a recorded `// W0.5-3 residue:` marker and raises the §2.6
  budget, which is an owner decision. **The owner approved a two-string
  increase on 2026-08-13** for the palette's availability copy — "Open a
  vault to use this command." and "This command is not available right
  now." (`SlateCommandRegistrar`). Mac carries richer per-capability
  reasons; matching them needs a capability model W5-1 does not build, and
  a generic reason spoken verbatim beats no reason at all. The increase is
  **pinned, not merely commented**: a fact asserts the palette's whole
  invocation surface produces exactly these two texts and no third, so the
  approved budget cannot drift upward silently the way an unpinned
  convention would.
- **PINV-2 — No ranking, ordering, or title rule exists host-side.**
  `fuzzy_score` and `section_title` are deliberately not exported; any C#
  equivalent is drift by construction.
- **PINV-3 — Exactly one `CommandRegistry` instance and one
  `AccessibilityNotificationDispatcher` for the shell.**
- **PINV-4 — Every registered command is reachable from the palette**, and
  every palette row invokes through `InvokeById` rather than calling an
  `ICommand` directly. The Quick Open precedent shows the failure mode:
  six of its eight commands are dead because the code-behind calls the
  underlying methods directly, bypassing `CanExecute` entirely.
- **PINV-5 — A Windows chord string is authored in exactly one place**
  (the chord table). Menus, palette rows, and spoken hotkeys read it.
- **PINV-6 — Byte→UTF-16 span conversion happens in exactly one helper**,
  with a fact covering a non-ASCII label. This is live, not theoretical:
  28+ shipped labels end in `…` (3 bytes, 1 char), and mac registers one
  palette command per saved query as `"Run query: {name}"` with arbitrary
  user text mid-label.
- **PINV-7 — Command-state refresh enumerates the registration table.**
  The four hand-maintained `RaiseCommandStates` lists are a verified drift
  surface — `ToggleReadingModeCommand` gates on `ActiveTab?.IsMarkdown` and
  is omitted from its list today. Registered commands requery by
  enumeration; a new command cannot be silently omitted.

## Recorded divergences (off-limits for re-litigation)

- **PD-1 — Home / End / Page Up / Page Down navigate the palette list on
  Windows. APPROVED 2026-08-13, and mac converges up.** Mac deliberately
  handles none of them (fn+arrows pass through to its text field). WPF's
  `ListBox` provides all four, they are standard Windows list behavior, and
  §W-C conformance expects them. The owner's call was **not** to keep this
  as a permanent divergence: mac gains the same keys under
  [#1105](https://github.com/coryj627/slate/issues/1105), on the reasoning
  that they are useful in a long list on any platform even though they are
  not a macOS palette convention. **This entry retires when #1105 lands** —
  until then it is a convergence-pending divergence, not an accepted one.
  **Retired by #1105 (PR #1383, 2026-10-16).** Mac now handles the
  same four keys by the same rules: bare Home and End select the first and
  last row; bare Page Up and Page Down move ten rows (`pageSize`, never
  below one), clamped and never wrapping; from no selection Page Down
  lands on the first row and Page Up on the last; any chord passes through
  (`CommandPaletteModel.selectFirst` / `selectLast` / `movePage`,
  `CommandPaletteView.pageNavigation`). fn+↑ / fn+↓ reach the palette as
  Page Up / Page Down (Apple's keyboard drivers rewrite fn+arrow to the
  page key), so they page too. The same change took `.function` out of
  mac's chord mask: macOS sets it on every arrow and page key itself, so
  the mask had been passing system-made bare arrows through to the field.
  The two hosts no longer diverge here.
- **PD-2 — The palette chord is Ctrl+Shift+P**, the direct ⇧⌘P map and the
  Windows convention. Verified unbound across every chord surface in the
  app. Non-toggling, matching mac: pressing it while open re-opens rather
  than closes; Escape closes.
- **PD-3 — Recents transition routes through core's `PaletteRecentsAdd`.**
  Mac hand-rolls the same LRU in Swift and does not call it. Behaviourally
  identical today, but core owns the policy, so the Windows host calls it;
  converging mac is a follow-up, not this issue's work.

## Accepted-risk register (off-limits for re-litigation)

- **PR-1 — Ctrl+Alt+{Left,Right,Up,Down} collide with JAWS table-reading
  commands, and with Windows Magnifier.** *(Basis materially changed
  2026-08-15 — the owner reports Magnifier runs roughly half the time on
  their machine and intercepts all four chords to pan the magnified view.
  That is a first-party Microsoft accessibility tool, not vendor
  software: in an accessibility-first app, these chords are unreachable
  for exactly the low-vision users most likely to be running it. The
  record below stands as W5-1's disposition, but the trade-off deserves
  re-deciding on this new information rather than being carried
  forward.)* These pane-focus chords shipped in W1-3 and `w3_spec.md`
  states the project's own rule that chords are vetted against AT binding
  tables precisely because JAWS owns this family. W5-1 **records** the
  conflict in the chord table rather than rebinding, because the issue's
  adjudication clause is explicit that already-shipping chords are recorded,
  not re-bound. Flagged to the owner as the one entry where recording may
  be the wrong answer; a rebind is its own issue.
- **PR-2 — Escape has roughly fifteen claimants** across window preview,
  overlays, editor, grid, and property templates, with precedence living
  implicitly in guard conditions. W5-1 adds the palette to this chain
  deliberately (innermost-first, gated on the palette being open) and
  documents its position; rationalising the whole chain is out of scope.
- **PR-3 — The chord table's coverage debt is inherited, and W5-1 pays it
  down rather than auditing every binding's correctness.** Beyond the 37
  catalogued entries the app also delivers 32 `ReadingNavigator` chords,
  grid Ctrl+F and Ctrl+Alt+S, editor Ctrl+E and Ctrl+Enter, property-row
  Ctrl+Backspace, F2 rename, Ctrl+1–9, and the Quick Open Enter-modifier
  family. Two documentation claims were false when this was written — `w3_spec.md`
  said the reading chords were "registered in chords.json" and both
  `WorkspaceTemplates.xaml` and `w_c_matrix.md` cited chords.json for
  Ctrl+Backspace, while no entry existed. **Both are true as of this
  issue.** The table records what ships; it
  does not re-adjudicate whether each binding was a good choice.
- **PR-4 — Eleven command objects have no invocation path and need
  dispositions, not silent registration.** Six `QuickSwitcherViewModel`
  commands are dead because the code-behind bypasses them; five more
  (`FocusNextPaneCommand`, `FocusPreviousPaneCommand`, `ToggleTagsCommand`,
  `ToggleDualPaneCommand`, `ToggleBooleanCommand`) have no binding at all.
  The registration-forward test forces the question. Disposition rule:
  overlay-scoped interactions are **not** app commands and are not
  registered (they are interactions of an open surface, like arrow keys in
  a list); capabilities with no surface are registered so the palette
  becomes their surface. Each decision is recorded in the catalog with a
  reason.
- **PR-5 — `Ctrl+S`, `Ctrl+Shift+[`, and `Ctrl+Shift+]` have no menu home
  and emit no UIA `AcceleratorKey`.** Registering them surfaces them in the
  palette, which is a real discoverability improvement, but adding menu
  items for them is a menu-design change beyond this issue.
- **PR-6 — A UI Automation pattern call acts under the seal (owner,
  2026-10-29, WB-15 / WD9).** I3's admission holds every route the
  shell's windows carry; a pattern call — Invoke, SelectionItem.Select,
  ExpandCollapse.Expand, Value.SetValue — reaches a control through its
  automation peer and carries no input, so the admission never sees it.
  WB-15's probe found all four acting under the seal (a shell button, a
  Files tree row and folder, the palette's field). Stock WPF controls give
  no hook between the call and the action, so refusing them needs a Slate
  subclass for every interactive control the shell uses; guarding only
  Slate's own peers would leave buttons, menu items and text fields open
  and make the behaviour inconsistent across controls. The owner recorded
  the exclusion: `UiaPatternProbeTests` (`InvokeOnAShellButtonActsUnderTheSealAsRecorded`,
  `SelectOnAFilesTreeRowActsUnderTheSealAsRecorded`,
  `ExpandOnAFilesTreeFolderActsUnderTheSealAsRecorded`,
  `SetValueOnThePaletteFieldActsUnderTheSealAsRecorded`) pin it, and the
  guard for every control is #1694, which closes this row.
  *Amended 2026-11-27 (plan 47 CB-38, #1695; the owner's CD26,
  2026-11-16):* the exclusion is standing. Every UI Automation pattern and
  range call, and UI Automation's `SetFocus`, stay outside the seal. A
  `SetFocus` passes no input preview: under the seal it focuses a Files
  tree row through the item peer a client reaches and selects it, and it
  moves the keys to a shell button without clicking it
  (`SetFocusOnAFilesTreeRowActsUnderTheSealAsRecorded`,
  `SetFocusOnAShellButtonActsUnderTheSealAsRecorded` pin both). The owner's
  decision: "Pattern calls and `SetFocus`: no." #1694 ended as won't-do,
  so the sentence above that names it as the guard that ends this row is
  superseded: no guard is planned, and this row stays as a standing
  exclusion that names pattern calls, range calls and `SetFocus`.

## Resolved before implementation

These four were open when the contracts landed and are now decided; each
becomes a binding contract line rather than an implementation choice.

**P15 — Invocation is dispatcher-affine.** `InvokeById` is a synchronous
FFI call and `ForeignActionAdapter` invokes the foreign action on the
calling thread, so a `CommandAction` invoked from the UI thread runs on the
UI thread with no marshalling. The registry is therefore **only ever
invoked from the dispatcher thread**; the action adapter asserts
`CheckAccess()` and throws otherwise. This is deliberately stricter than the
`enqueueUi` pattern the scan and vault listeners use — those receive events
from Rust-owned background threads, whereas command invocation is always
user-initiated from a UI surface. If a future caller needs background
invocation it marshals to the dispatcher first; the registry does not
acquire an `enqueueUi` seam speculatively.

**P16 — `sidebar_pinned_order` is the action-catalog order, declared by the
bridge.** The question's premise was wrong: `FilesSidebarViewModel._pinned`
and `._recents` hold **file paths**, not command ids, and are unrelated to
this parameter. Core wants the sidebar *action catalog's* id order, which
mac supplies from `SidebarActionCatalog.actions.map(\.id)`. It matters
because `Registry.List()` sorts by `(section, id)`, so passing an empty
list renders the Sidebar section alphabetically rather than in catalog
order. The bridge declares an explicit ordered id list mirroring mac's
catalog order and passes it — data, not policy, exactly as the FFI doc
specifies.

**P17 — One app-lifetime registry, registered once at shell
construction.** Commands are registered a single time; their actions
resolve live state through a provider rather than capturing a workspace
instance, so vault open and close never mutate the registry. This keeps
P2's "a `true` return is a fatal conflict" rule meaningful (re-registering
per vault would make replacement the normal case) and makes the
registration-forward drift test deterministic. Vault-scoped commands refuse
through the availability gate; the palette itself refuses to open without a
vault via `CommandPaletteNeedsVault`, so a registry holding vault-scoped
commands with no vault open is a reachable but harmless state.

**P18 — `PaletteSections` is computed once per query change**, stored on
the view model, and read from that field by rendering, navigation, and the
filter count. Mac re-enters the FFI several times per render through
computed properties; the Windows host does not, and the stored value is
keyed to the open snapshot, so no cache-invalidation question arises
(P4 makes the snapshot immutable for the palette's lifetime).

## Design pass — modal surfaces and key routing (stopping rule 4, 2026-08-13)

`24_red_team_protocol.md` rule 4 fired: three consecutive rounds produced
blockers in one subsystem, so this is written **before** more code.

| Round | Blocker | Where |
|---|---|---|
| 1 | Blanket modifier swallow killed text editing and PD-2 | `Window_PreviewKeyDown` palette branch |
| 2 | AltGr still swallowed; palette/Quick Open exclusion unenforced | same branch |
| 3 | Palette opens on top of the other seven sheets | same branch |

**Why each fix was incomplete.** The branch answers three different
questions in one `if` chain, and every round fixed one of them:

1. *Does the palette want this key?* (navigation, Enter, Escape)
2. *Would this key fire a shell command underneath the overlay?*
   (modality suppression)
3. *Does the focused text field need this key?* (editing passthrough)

Question 2 is not the palette's question at all — it belongs to whatever
modal surface is open. The app has **nine** `IsDialog` overlays declared
as siblings in one `Grid` cell with no `Panel.ZIndex` anywhere, so paint
order is declaration order and "which surface is on top" is implicit in
the XAML's line numbering. Each overlay hand-rolls its own modality:
its own scrim, its own `PreviewKeyDown` on its own element, and — for
Quick Open and the palette only — `IsEnabled` `DataTrigger`s on the
shell roots. **Nothing knows the set of open surfaces**, which is why a
guard written for one of them silently omits the other seven.

**The design: one modal-surface registry, one routing decision.**

- **`ModalSurface`** — an enum or ordered list naming the nine overlays
  and their precedence. Declaration order becomes explicit data instead
  of an accident of XAML line numbers.
- **`MainWindow.OpenModalSurface`** — a single computed property
  returning the topmost open surface, derived from the view-model flags
  that already exist (`QuickSwitcher.IsOpen`, `Palette.IsOpen`,
  `Workspace.AddPropertySheet`, `BulkRenameSheet`, `CitationDetails`,
  `CitationSummary`, `FilesCiting`, dashboard editor,
  `BaseQueryBuilderSheet`). No new state.
- **Opening is gated on it.** A surface may only open when nothing of
  higher precedence is up; the palette chord refuses (or dismisses the
  incumbent, per surface) rather than stacking. This replaces the
  one-off Quick Open dismissal round 2 added.
- **Key routing asks the registry, not the palette.** While a modal
  surface is open the window handler consults that surface's descriptor
  for the three questions above, so suppression policy lives with the
  surface rather than being re-derived in the palette's branch.
- **Text-editing passthrough becomes a property of the descriptor**, not
  a special case: a surface that owns a text field declares it, and the
  allow-list (including the AltGr arm) is applied once, in one place,
  and is unit-testable because it stops being a `private static` on
  `MainWindow`.

**Scope discipline.** Retro-fitting all nine overlays onto the registry
is larger than W5-1 and would rewrite W4-4/W4-5/W4-6 surfaces this issue
does not own. W5-1 therefore ships:

1. the registry and the `OpenModalSurface` predicate,
2. the palette gated on it — which fixes the round-3 blocker for all
   seven sheets, not just Quick Open, and
3. the routing/allow-list extraction, made `internal` so the whole table
   is pinned by unit facts rather than only by a journey.

Converting the other eight surfaces to open through the registry is
filed as follow-up work, with the registry already in place to convert
onto.

## Round record

Per `24_red_team_protocol.md` §Per-round record.

### Round 1 — four dimensions (correctness, accessibility, completeness/drift, lifecycle/re-entrancy)

Heavy convergence: three findings were reported independently by three or
four reviewers, which removed any doubt they were real.

**Fixed — each case where the code contradicted something this branch asserted:**

- **The modal swallow ate text editing and PD-2** (4/4 reviewers). Every
  modified key was marked handled at the Window's `PreviewKeyDown`, the
  tunnel root, and WPF runs a `TextBox`'s `InputBindings` only for
  UNHANDLED events — so Ctrl+A/C/V/X/Z and every Shift-selection key were
  dead inside the palette's own search box, and AltGr (which WPF reports
  as Ctrl+Alt) made several characters untypeable on German, French and
  Polish layouts. The same line ate Ctrl+Shift+P, leaving PD-2
  unreachable. Fixed with a text-editing allow-list; the shell-chord
  deny-list could not serve alone because it predates Ctrl+J,
  Ctrl+Shift+E and Ctrl+R.
- **Focus restore stole focus back from the invoked command** (3/4). A
  command that opens its own surface queues its focus at the same
  dispatcher priority during the invocation, so the palette's restore ran
  last and undid it.
- **Nothing dismissed the palette on a vault transition**, so P14's
  forbidden state was reachable — permanently, if the new vault failed.
- **The license-header CI gate was failing** on a missing SPDX header.
- **The palette's own chord was absent from the chord table**, in the
  issue whose job is to make that table authoritative. The drift test
  scrapes only declarative sources and Ctrl+Shift+P is delivered
  imperatively; now recorded with an allow-list entry.
- **PINV-7 was false as shipped** — the enumerating refresh had zero
  production callers. Now wired.
- **The empty state published nothing to UIA** (its name sat on a bare
  `Panel`, which creates no peer), and **a closed palette left its search
  box and results list in the tree** (neither child carried a
  `Visibility` of its own, so the guarded list type was inert).
- **A throwing `ICommand` escaped the palette's catch chain** as a
  non-`CommandException` and reached the dispatcher.
- Data errors: `slate.file.newNote` and `slate.file.moveTo` recorded
  `mac: null` while mac ships ⌘N and ⇧⌘M; `slate.file.cancelImport`'s
  hint diverged from mac's, which is load-bearing (it tells the user
  completed copies survive).
- Behaviour: double-click on a section header or on empty space invoked
  the selection; the first-selection suppression flag survived an open
  that produced no selection change.

**Test-coverage gap closed:** the production `IsAvailabilityRejection`
had no test at all — the palette's routing facts assert against a fake
seeded with the same constants, so deleting a clause left every test
green.

### Round 2 — verification (re-ran every round-1 mutation)

**The headline result: 7 of 12 round-1 fixes had NO test anywhere.**
Reverting them left the suite byte-identically green, so the claim "each
round-1 fix works" was unfalsifiable for a majority of them — the
recorded W4-8 lesson reproducing almost exactly. Gated: the SPDX header,
the chord-table rows, the `ActionFailed` wrapping, and the chord data.
Ungated: the text-editing allow-list (FlaUI only), the PD-2 re-open, the
focus guard, the vault dismissal, the enumerating refresh, the UIA
hosting, the double-click gate, and the suppression disarm.

**Three new confirmed defects, two of them false claims in this document:**

- **AltGr was still swallowed.** The round-1 record claimed the
  allow-list fixed it; it did not. WPF reports AltGr as `Control|Alt`,
  which fell through to the allow-list's final `return false`, so nine
  ordinary Polish letters and the German `@` and euro sign were dropped.
  Now distinguished by the right Alt key being physically down.
- **PINV-7 was wired to one of four refresh points — and not the one
  holding its own cited example.** The vault-lifecycle refresh fires on
  vault transitions; `ToggleReadingModeCommand` gates on the active tab
  being Markdown and needs a requery on tab switch. The workspace refresh
  now raises a hook the shell answers with the enumerating pass. The
  sidebar and quick-switcher lists remain hand-maintained; that residue is
  real and recorded rather than claimed closed.
- **Nothing enforced the palette/overlay mutual exclusion** the code
  comment asserted. Ctrl+O then Ctrl+Shift+P left two `IsDialog` overlays
  and two hit-test scrims live, with Quick Open's key handler unreachable
  behind the palette branch. Quick Open is now dismissed first.

**A round-1 finding that measurement refuted.** The claim that a closed
palette leaves its search box and results list in the UIA tree did not
hold: a mutation removing both `Visibility` bindings left the journey's
closed-palette assertion green, so the children do leave the tree with
their collapsed ancestor. The bindings are kept as precautionary and
labelled as such in the XAML. This is the recorded pattern — a finding
reasoned from framework behaviour measured in an earlier wave, wrong
here.

**Gates added, each mutation-verified:** a unit fact for the vault
dismissal (reverting it fails on P14's forbidden state), and two journey
legs — PD-2's re-open-with-cleared-query, and the closed-palette
absence of both child surfaces.

**Deliberately ungated, and said so in the source:** the suppression-flag
disarm. Investigating why no test could bite it showed the state is
unreachable — `Open()` re-arms the flag every time and P4 freezes the
snapshot, so a palette that opens with zero rows can never gain one. The
line stays as defensive hygiene; a test that passed either way would be
worse than none.

**Also resolved:** the intermittent 17/18 accessibility result flagged in
round 1 was `GridConformanceTests.MatrixConformanceHolds` failing against
a stale `GridConformanceHost` binary — the recorded trap. Rebuilt; 18/18
twice consecutively.

### Round 3 — verification + fresh eyes, then the design pass

**Verification found 2 of round 2's 3 new gates gate nothing**, and that
my AltGr fix was HALF a fix, live on HEAD: the clause tested
`modifiers == (Control|Alt)` by exact equality, so `Control|Alt|Shift`
never reached it — and that is how the UPPERCASE forms of the nine
Polish letters round 2 cited are typed. Nine lowercase letters fixed,
nine capitals left broken, recorded as closed. Now stripped of Shift
before the comparison, with the shifted rows the test table was missing.

**Fresh eyes found the third consecutive blocker in the same subsystem**
— the palette opened on top of the other seven sheets, because round 2's
guard covered Quick Open alone. That fired stopping rule 4, so the
design pass above was written before any further code.

**A round-1 finding was refuted by measurement, then the refutation was
itself corrected.** The closed-palette children do remain in the UIA RAW
tree; what hides them is WPF dropping invisible elements from the
CONTROL view, not the `Visibility` bindings. So the bindings are
redundant (round 2's conclusion) but not for round 2's reason, and both
comments that claimed otherwise are fixed.

**FlaUI was put in order as its own pass.** Twelve of thirteen journeys
silently degraded to a three-second smoke on a non-interactive runner —
including the palette journey, while P13 claims all three drift tests run
in CI. All thirteen now share one gate that honours
`SLATE_REQUIRE_UI_AUTOMATION`. The Ctrl+Alt+arrow chords are registered
process-wide by AMD, NVIDIA and Parsec on this box, so the suite now runs
the `RegisterHotKey` probe itself and labels the skip instead of
asserting what reads like a product defect. That probe returned FREE
early in the session and TAKEN later, which is exactly why two rounds
disagreed over 17/18 vs 18/18 — both were right when measured. Making
the chord leg skippable then unmasked a second, deterministic failure in
`FluentShell` that the suite had never reached; the palette was ruled out
by deleting `ObservePalette()` and reproducing it byte-identically, and
it is filed as
[#1107](https://github.com/coryj627/slate/issues/1107).

**Residue closed.** The shortcut-slot resolvers returned a fresh adapter
per resolve, making PINV-7 silently false for those nine ids; they are
now cached per sidebar instance. And the AltGr arm's dependency on the
shell-chord deny-list is now a build break rather than a comment —
driven from the chord table, because the first version scraped XAML
`KeyBinding`s and did not bite on Ctrl+Alt+F, which a code-behind
handler delivers.

**PINV-7 remains PARTIAL and is stated that way deliberately.** The
workspace and vault refresh points enumerate; the sidebar and
quick-switcher lists are still hand-maintained. I claimed this invariant
closed twice when it was not, so it is now recorded as residue rather
than as a fix.

**Carried, with reasons.** The §2.6 pin's reflection has escapes a
reviewer enumerated (a `public const`, a `static readonly`, or a literal
in another type). No fact enumerates the app's `ICommand` properties, so
PR-4's "the drift test forces the question" is not yet mechanised. The
menu-scrape twin does not reach context menus. Splitter-arrow and
property-row stepper chords remain unrecorded, and the forward chord
comparison keys on bare strings, so a duplicate string can shield a
missing row — the same under-match class already fixed once in
`CommandDriftTests`. *(That last item was closed in codex round 2 — see
below.)*

### Codex round 1 — needs-attention, two highs

Both highs were the same shape as the internal rounds: **a gate that
does not reach the code it claims to protect.** The design pass's own
modal exclusion had no test, and the palette open path was reachable
around it. Closed with facts over both, mutation-verified.

### Codex round 2 — needs-attention, two highs and two mediums

Every one of the four was the *under-match* class again, which is now
the recorded signature of this issue's defects.

- **The modal mapping was untested, and its comment was false.** It
  claimed compile-time exhaustiveness while carrying a `_` arm. Now a
  pure function over a named `ModalSurfaceState` with no wildcard, so
  CS8509 makes a new surface a build break, plus a fact asserting one
  flag lights exactly one surface.
- **A menu accelerator could name the wrong valid id.** Resolving
  accelerators from the table closed the hand-typed hazard but not the
  identity one. Now each accelerator must name the id backing that same
  item's `Command`; verified by swapping Split Right and Split Down,
  which the old gate passed.
- **All nine shortcut-slot labels bypassed mac parity in silence.** mac
  generates them as `sidebarOpenShortcut(1), "Open Shortcut 1"`, which
  the identifier-comma pattern cannot match, and the loop skipped
  unparsed ids with a bare `continue`. Now parsed, and an unparsed shared
  label must be dispositioned rather than skipped.
- **The scoped chord comparison built both sides from the table.**
  `Assert.Contains(("Up", PropertyRow), declaredByScope)` only restated
  that the table had a row it already had, so deleting the real
  `StepUpCommand` binding or the splitter's `Key.Up` arm left it green.
  The expected side is now scraped from `WorkspaceTemplates.xaml`'s
  `PropertyRowViewModel` templates and `WeightedSplitPanel.Thumb_KeyDown`,
  checked in **both** directions, and extended the same way to the
  Reading and Grid scopes — including the navigator's twelve generated
  heading chords, whose loop bound is read from the source rather than
  hard-coded at six. Both of codex's named mutations now fail, each
  naming the correct scope. A scope with neither a scrape nor a written
  reason is now a test failure, so the exemption list cannot grow
  silently.

**Self-QA on that last fix, before codex saw it.** The first version
exempted `Palette` and `QuickOpen` with written reasons, and the Palette
reason — "an imperative handler whose arms carry selection logic rather
than a scrapable gesture list" — was **not true of the code**.
`HandleCommandPaletteKey` is a flat `switch (e.Key)` under one
`modifiers == ModifierKeys.None` guard. So the exemption would have left
the single surface W5-1 actually adds as the only scope still checked
table-against-table, which is precisely the defect the fix existed to
remove, reintroduced one level up and dressed in a reason. Both scopes
are now scraped: the palette's switch, and Quick Open's three bare `if`
arms plus the modifier switch behind its commit. All fifteen rows agreed
with the table on the first run, and the table was written before the
scrapes existed.

That work also produced a **negative control worth recording**. Quick
Open's modifier switch is duplicated verbatim in a second handler
further down `MainWindow.xaml.cs`. Mutating the copy *inside*
`HandleQuickSwitcherKey` fails the gate; mutating the identical copy
*outside* it leaves the gate green. The scrape is therefore bounded to
the method it names, rather than matching a lookalike elsewhere in the
file — which is the same under-match hazard in its other direction, and
the only place in this issue where it has been positively disproved
rather than argued.

Only `Editor`, `Global` and `None` remain exempt: AvalonEdit's key
handling is a third-party control's, and `Global` has its own
both-direction check against `MainWindow.xaml` plus the imperative
allow-list. *(The `Editor` reason was false too — see round 3.)*

### Codex round 3 — needs-attention, three highs, two mediums, one low

Every finding was again the under-match class, and three of the six were
in code written to close the previous round. All six are closed, each
mutation-verified with codex's own stated mutation.

- **High: the live state mapping had no test at all.** `IsOpen` became
  exhaustive and gated, but `CurrentModalSurfaceState` — which fills that
  record from live view models — was never exercised. Crossing
  `DashboardEditor:` to read `BaseQueryBuilderSheet` left the suite green
  and the palette opening beneath an open dashboard editor. The comment
  claimed a wrong-property error would be "visible" in a flat list of
  named assignments; **readability is not a gate**. Now each named
  argument must read the property that bears its name.
- **High: a menu accelerator's click-handler id was hard-coded.** The
  identity fix credited `QuickOpen_Click` with Quick Open's id from a
  dictionary, so pointing that handler at `Palette.Open()` advertised one
  command's chord while running another, gate still green. The allow-list
  now carries the call each handler must contain.
- **High: every source scrape treated comments as executable code.**
  Comment out the splitter's `Key.Up` arm and leave the text, and the
  chord is gone from the product while the scrape still reads it — dead
  source passing both directions and the non-empty guard. All scrapes now
  run through one comment stripper, itself gated in both directions
  (commented code must vanish; a `//` inside a string literal must not
  eat the line).
- **Medium: the `Editor` exemption reason was false.** Ctrl+E, Ctrl+Enter
  and Escape are handled by Slate's own `SlateTextEditor.OnPreviewKeyDown`,
  not by AvalonEdit. That is the **third** untrue rationale in that list —
  after Palette and Quick Open, caught in self-QA one commit earlier. The
  pattern is now unmistakable: a prose reason is the easiest place to
  hide, so the list is down to `Global` (which has its own check) and
  `None` (no chord), both structural.
- **Medium: P9's focus step was requested, not completed.** The
  subscriber queued `Focus()` at `Input` priority, so on a double-click
  the row still held focus while the availability gate ran, the
  unavailable reason was announced, and the command executed. The
  ordering test logs the *event*, so the subscriber could have been a
  no-op. Now synchronous, and gated. The open path still queues, and must
  — the overlay is not realized when `IsOpen` flips.
- **Low: the "CS8509 build break" was not real.** CS8509 is a warning,
  nothing promoted it, and CI runs a plain `dotnet build`, so a new
  surface would have shipped defaulting to "not open". Promoted to an
  error rather than softening the claim, because the claim describes the
  behaviour we want. Verified: removing an arm now fails the build.

### Codex round 4 — needs-attention, eight highs, two mediums

**Stopping rule 4 fired.** Rounds 2, 3 and 4 all produced blockers in one
subsystem — the source-scraping drift gates — and round 4's
recommendation for six of its ten findings was the same architectural
change. That is the protocol's signal to stop patching and design.

**Four were defects, and are closed:**

- **P4 was violated on a one-chord-press path, and a test pinned the
  violation.** PD-2 makes Ctrl+Shift+P re-open rather than toggle, so
  `Open()` is re-entered while open — and it re-read the registry and
  re-read recents from **disk** on every press, three lines below a
  comment promising a whole-lifetime snapshot. P4 is unambiguous:
  "Neither refreshes while the palette is open." A re-open never closes
  it. `OpeningWhileOpenReopensRatherThanToggling` asserted
  `ListCommandsCalls == 2`, so the contradiction between the test and the
  contract was committed rather than overlooked. Both were mine.
- **Three gates took the first regex match, not the right one.**
  `MethodBody` and `ClickHandlerId` resolved a member by name and read
  declaration one of N; an unused overload above the shipping handler
  defeats all eight palette keys, all seven Quick Open keys and all three
  editor chords at once. Overload ambiguity is now a failure — the same
  correction applied to the `ModalSurfaceState` scrape one commit before,
  which should have been applied here at the same time.
- **The registrar scrapes bypassed the comment stripper entirely.**
  `ChordTableTests` was routed through it and `CommandDriftTests` was
  not, so the dead-source hole stayed open in the twin that maps menu
  items to command ids.

**Six were the ceiling of the technique, and are filed as
[#1108](https://github.com/coryj627/slate/issues/1108).** Dead text in a
string literal or an inactive `#if` satisfies any regex scrape, and the
stripper cannot close that — it must preserve literal contents or a `//`
in a URL would eat live code. A local alias
(`bool isDashboardEditorOpen = workspace?.BaseQueryBuilderSheet is not
null;`) defeats the name-substring pairing, and that one is reachable by
ordinary refactoring rather than by intent. Mac's three Swift scrapes
have no stripper at all. The fix codex recommends for all of them is
semantic analysis or a production seam, across ~15 scrapes in four
files — test infrastructure that serves every drift test in the repo,
and not command-palette work.

**Owner decision, 2026-08-15: file and merge.** The open bypasses require
deleting live code *and* preserving its text in a literal, which does not
clear the "reachable without multiple independent coincidences" bar the
review itself set.

**The honest summary of six review rounds:** every finding, in all of
them, was one class — a gate that does not reach the code it claims to
protect. Round 3 found three of its six findings inside round 2's fixes;
round 4 found four inside round 3's. The gates are materially stronger
than they were, and their remaining limit is now written down and owned
rather than assumed away.

**W7-7 PR 9 — #1254, contract 40 R-11 (2026-09-23).** The NVDA pass's stale "Selected: New Canvas" (F11) came from the view, not the view model: a list synchronized with its current item selected the fresh grouped view's FIRST row on every `ItemsSource` swap, and the pointer route handed that row to the view model as the user's choice. The swap now runs inside the selection-sync guard, the list sets `IsSynchronizedWithCurrentItem="False"` and its grouped rows virtualize; P7 and P10 stand unchanged. (This line first said a "synchronous-by-decision rule" stood too; no such rule can stand against locked decision 05 §4 — see #1275 below.) Current evidence: the view-hosted `TheShippedListAnnouncesOnlyTheViewModelsSelection`, `TheGuardAloneKeepsASynchronizedSwapSilent` (the guard alone, with synchronization switched back on) and `AQueryThatRemovesTheSelectionAnnouncesItsReplacementThenTheCount` (a removed selection's replacement is announced exactly once, before the count), with `GroupedRowsVirtualize` and `RecomputeScalesLinearlyInRowCount`. The announcement-stream leg of `Palette_TypingAnnouncesOnlyTheFinalCountAndSelection` waited for PR 1's desktop listener (#1244), and until then the journey asserted the on-screen selection only. The leg was completed at the W7-7 wave close (2026-09-30): the journey registers the listener once the window exists and asserts both legs as core renders them — one count for the final query and no selection naming a non-final row, then no selection line and one count when the selection survives the query. That leg found the count spoken ahead of a keystroke already typed under NVDA; the count now waits for queued input (P10 as amended).

**DS-10 (#1811) — a second level of choices, and a stall under NVDA (2026-11-05).** A command can replace the rows with a short list of choices (`OpenChoices`), which Switch Theme… does. The choices become the snapshot core ranks, so P18, P7 and the count window hold unchanged; a choice isn't a command, so it reaches neither the registry nor the recents, and the command that opened the list is what's recorded. P14 has one exception: the list opens with no vault, because a theme isn't a vault's, and the vault transitions still dismiss it. The stall: opening the palette under NVDA froze the app and NVDA for about 68 seconds, in three UIA timeouts of about 22 seconds each. A dump on the stall shows the UI thread inside `TextStore.GetTextExt` (TSF's lock, granted in `GetMessage` between dispatcher operations), running `UpdateLayout`, `fireAutomationEvents` and `UpdateSubtree` for the new rows; raising a property event there builds an RCW for the host provider, which needs the UIA worker, and that worker is waiting on the UI thread to answer NVDA's read of the search field. `CommandPaletteResultsPresenter` now runs the layout in the operation that publishes the rows and scrolls to the selection, so TSF finds nothing pending. Measured with the first palette open as the probe: after a Settings visit, 10 stalls in 35 runs before the change, and 0 in 34 after it. With no Settings visit, 0 in 28 before it. Why a visit to Settings widens the window wasn't found: not the combo's list, not the focus it closes from, not its `DataContext` going null. Evidence: `TheRowsAreLaidOutInTheOperationThatPublishesThem`.

**Plan 47 CB-34 — #1834, a typed command name runs that command (2026-11-24).** Typing a command's name and pressing Enter could run another command, for two reasons. Core put a typed query's sections in declared order, so a weak hint match in an early section came before an exact label in a later one: over the 189 registered commands, 16 typed names put another command first ("Settings" led with Close Pane, "Save" with Refresh Sync Diagnostics). And P7 kept a selection the palette made at open while its row still matched, so a Recent row whose hint matched the name stayed selected. With the ranking fixed and P7 kept, a name still ran the open's row in 282 of 35,721 (open row, typed name) pairs (step 0, a probe of core's ranking copied from `main` f363a597). The owner's CD23 (2026-11-16): sections in best-match order; an untouched selection follows the first row; no new sentence. P1, P7, P10, T1, T1′, T3, T6 and I5 above carry the change. The owner's answer of 2026-11-23, "Silent follows (Recommended)", is P10's amendment. DS-10's record above says P7 holds unchanged for a list of choices; since CB-34 the current choice is a seed (P7 as amended), so typing a choice's name selects that choice. The Mac keeps `main`'s rule until #1954's line for #1834 lands; core's order reaches it now. With the keys on a row, a typed letter ran WPF's default text search over each row's type name, so "s" took the keys and the selection to the first row from any other row; a search over the labels, tried during review, moved the keys with a "Selected:" line that NVDA then repeated as the focused row (the spot check of 2026-11-24), so the list's letter search is off (`CommandPaletteResultsPresenter`) and a letter typed with the keys on a row moves nothing. Filed on the way: with the keys on a row, the arrows move the selection and not the keys, on `main` too (#2057). Evidence: `palette.rs`'s `an_exact_label_match_is_the_first_row_whatever_its_section`, `sections_come_in_the_order_of_their_best_row` and their neighbours; `CommandPaletteTests.TypedName.cs`, `TypingACommandsNameAndPressingEnterRunsThatCommand` and the census `EveryRegisteredCommandsTypedNameRanksItFirst` among them; the shell gate's `Palette_TypingAnnouncesOnlyTheFinalCountAndSelection`, whose third leg types "settings" and opens Settings.

**Plan 47 CB-35, #1837: every search field's list is laid out in the operation that publishes it (2026-11-26).** DS-10's flush now holds beyond the palette. Quick Open, search, the Files filter, Move To and the canvas card and file pickers each end every publication of their list (a keystroke's setter, a posted rank or search, a folder page, a failure, a scope change, Clear recent searches, the open and the reader's close) with `PublishedList`: the dispatcher's layout pass, and the chosen row shown inside the list when the publication chose it. The arrows show their row on the key route that runs (the window's for Quick Open and search, the sheet's own for Move To), and Move To's sheet still follows them. A Move To folder page and a silent Quick Open re-rank that leaves the reader's row in place scroll nothing. The letter search on the lists of Quick Open, search, the Files filter, Move To and the pickers is off, as on the palette since CB-34. Search's list no longer scrolls a selection made from outside it, such as a UI Automation client's Select on an off-screen result. The `SelectionChanged` scroll that did so deferred its scroll to the Loaded pass on a list that had not yet shown; the arrows and the publications show the row instead. The facts read WPF's own layout queue (`ContextLayoutManager`, by reflection, with a premise fact), not one list's subtree, because the pass TSF runs is the dispatcher's. After a keystroke, the field's own relayout and its caret's scroll stay pending, as they do in the palette's field. The census `EverySearchFieldIsClassified` holds every text field in the app to this record. The grids and the canvas outline (the bibliography, Bases, the canvas and graph filters, the graph inspector, Bulk Rename) are CB-35b, #2070. Not covered: a text field holding the keys while an unrelated list republishes (#1955); a close that a landing follows (opening a Quick Open or search result); and whether a keystroke's setter, and so its settle, runs inside a TSF write lock under IME composition, touch-keyboard autocorrect or dictation (step 0 measured plain typing and the emoji panel only). A timed NVDA probe saw no stall on Quick Open or search on `main` or with this change, and none on the palette with DS-10's flush removed, so it bounds the rate and does not show the difference. Evidence: `SearchFieldPublicationTests`, `EverySearchFieldIsClassified`, `TheLayoutQueueReaderReadsWhatWpfHasPending`.

**Plan 47 CB-35b, #2070: the grid and tree search fields lay out their rows in the operation that publishes them (2026-12-11).** CB-35's rule now holds for the bibliography's search, the Bases quick filter, the canvas filter, the graph filter, the graph inspector's name query and Bulk Rename's two key fields. Each settles with `PublishedList` at the end of its own handling of a publication: the window's handlers for the bibliography's entries and Bulk Rename's runs; the Bases surface's `OnResultPublished`; the graph surface's `OnLineageEnded`, on every arm (an install, a rows-only failure, a pair failure, a rejection), the graph's one publication settle, since the document raises an install's lineage end straight after `PublicationInstalled`, in the same call; and the canvas surface's handler, the last subscriber of its outline's publication. The graph's two keystroke handlers settle inside their guards, so an install's own write of the field runs none. The bibliography's Reload raises its loading line before its clear publishes, so nothing its operation changes comes after the clear's settle. No settle sits in `AccessibleDataGrid.Bind`, or in a property callback whose writer goes on after it: neither knows where its caller's operation ends, and a settle at `Bind`'s end, or at the end of the canvas surface's model swap, moved the board of a canvas pane behind another tab (measured). Four routes are admitted, each a writer that goes on after a member's settle. Ctrl+J's `JumpToBibliography` writes the bibliography's search text, the window's entries handler settles, and then the writer closes the sheet and switches the leaf; the keys are in no search field there, so CB-35's TSF hazard does not apply. The canvas filter's Clear (the header's button or the palette's command) writes an empty needle, the outline's handler settles, and then the writer announces the clear. The canvas filter's Escape rung does the same and then moves the keys to the projection. The marks list's jump to a marked card the filter hid clears the filter the same way, and then the sheet closes and the card's landing is posted. On each route the member's rows are laid out at that settle, and nothing the writer does after it publishes a member's rows. Because `Bind` cannot know where its caller's operation ends, its silent re-apply of a held sort no longer lays out (the lead's ruling 5), unless the grid holds the keys: then the sort focuses the reader's cell again, and that lays its row out. The reader's own sorts still lay out. The graph inspector's group query is no member: it styles a group of the diagram's nodes and neither filters nor selects a list. The census names each member's list by the id the shell gives it, in XAML or in code, and Bulk Rename's preview grid by its `x:Name` while it is the one grid that answers the substrate's default id. Not covered (#1955): a selection moved in another pane while the keys stay in a member's field, a renamed canvas's model swap under its filter, and a sheet's open. Evidence: `SearchFieldPublicationTests` (its `Grids` part), `EverySearchFieldIsClassified`, `CanvasNavigatorTests.ABoardHiddenBehindAnotherTabStaysStillWhenItsTableHoldsASort` and `AFollowingBoardHiddenBehindAnotherTabScrollsToTheSelectionWhenShown`.

**#1275 — the palette ranks off the UI thread (2026-09-26).** Locked decision 05 §4, principle 2 ("Callers dispatch off the UI thread") governs every FFI call the palette makes: the open-time `ListCommands` and recents load (P4), every `palette_sections` ranking (P18) and the recents write after a successful invocation (P9 step 4, P11) now run on one serialized work lane, never on the dispatcher. Each query change is a request tagged with a generation; only the latest generation's result is published, on the owning thread and atomically, so rendering, navigation and the count still read one stored result per query change (P18). The P7 selection rule is applied at publication, not at request, so R-11's one selection per query change holds across the hop. The keys act on the published list (P7): Enter runs the selection on screen at once, even while a newer query's rows are on their way, and does nothing while nothing is published; a rank that fails resolves its generation with the list left as last published, so nothing waits on it — a cancellation-shaped exception counts as a cancellation only when that request's own token was cancelled, and only the latest generation's failure is logged. P10's trailing window opens at the keystroke, and the count speaks once that window has elapsed AND that query's rows have published. P9 step 4 across the lane: the recents transition is handed to the lane — its FIFO place puts it ahead of the next open's recents read and of teardown — and the palette then retires in the same dispatcher turn, so a surface the command opened (Quick Open, Search) is the one open modal when that turn ends and takes focus with no palette above it; "record, then dismiss" orders the transition's place, not the surface's lifetime. The palette is sealed while a command it runs is running (Invoking) OR while any thread-modal loop runs over the shell (ModalLoop — the owner's option (a) after codex round 4, contract 40 OD-8): a message box, a common dialog or a WPF `ShowDialog`, including the unsaved-changes prompt closing the app raises, which is not the palette's invocation at all. While sealed, nothing the palette owns publishes, changes or speaks and the published list stays on screen (P9 keeps the palette up until a command succeeds); when the last cause ends the seal lifts — a successful command dismisses instead — and the current query ranks again when the seal took a pending rank or an unspoken count or the query changed. The shell reports modal loops through `ShellModalLoopMonitor`: `modalLoop = !IsWindowEnabled(shell) || ComponentDispatcher.IsThreadModal`, read on the shell's `WM_ENABLE` and on `EnterThreadModal`/`LeaveThreadModal`. Both signals are needed: a message box never enters WPF's thread-modal state (only the disabled shell says it is up), and a common or WPF dialog whose owner is not the shell may leave it enabled (only `IsThreadModal` says so). The prompts the app raised without an owner are owned by the shell. The seal holds over the whole shell, open or closed (codex rounds 5 and 6, owner decisions): while Sealed only Escape acts, and only on an open palette (T9) — so once Escape has dismissed the palette under its running command, nothing in the shell acts until the command returns (pointer motion and input inside an already open popup excepted — contract 40 AR-49). One check decides it for every route: `MainWindow.SealTakes`, the first statement of the window's key route and the whole of the window's other preview input handlers (key release, text, pointer press and release, the wheel), of its access-key gate, and of one class handler on `Control` for each double-click event (codex round 7: `Control` listens to presses past handled and raises a fresh, unhandled double-click on the control — the saved-queries list ran a query on one — so the gate applies the owning shell's check to that event before any instance handler sees it). The window is the root of every input route in the shell, so a key the check takes runs no later handler, no input binding (the window's XAML bindings included — `CommandManager` translates only an unhandled key), no mnemonic (WPF's loop translates only an unhandled key, and the access-key gate leaves a mnemonic that arrives anyway no target) and no menu mode; a pointer press it takes clicks nothing, no double-click acts, no context menu opens, and a wheel turn pans or zooms nothing. The gate is on input, not on command execution: every shell command is a view-model `ICommand` its source runs directly, where no routed event sees it, and the palette's own command runs while Sealed. Closing the window is not gated — a command may close the shell while it runs (T8 step 6, T11). `ShellSealAdmissionCensus` pins that the seal is read nowhere else, that every window-level input handler is the check, that the double-click gate is registered on `Control` past handled and nothing in the shell acts on a double-click ahead of it (no override of the double-click virtuals, and every click-count read reviewed), and that nothing in the shell listens past a handled input or ahead of the routes; contract 40 AR-48 records the paths that are not input, and AR-49 the pointer motion and popup-local input the check does not take (codex round 8, the final check: approve). (Round 5 had put the check inside the palette-open branch, on Ctrl+Shift+N and Ctrl+Shift+P alone; with the palette closed but Sealed, Ctrl+Shift+N, Ctrl+Shift+F, Ctrl+O, the XAML bindings and the menu's access keys were live again.) A write that throws, or reports that it did not persist, is logged (`PaletteWorkFailed`). Teardown shuts the palette down before the command source goes: every request in flight is made stale, its tokens are cancelled and released, and the shell waits (bounded) for the lane — a pending recents write included — to go quiet, so nothing that completes afterwards publishes or announces. A superseded rank already running completes and is discarded (contract 40 AR-22). The state machine this describes is below. Evidence: `ASlowRankLeavesTheDispatcherPumpingAndTheRowsUntouched`, `OnlyTheNewestQueryPublishes`, `TheSelectionMadeWhileARankRunsIsTheOneThePublicationKeeps`, `EnterRunsTheSelectionOnScreenWhileANewerRankIsPending`, `EnterBeforeAnythingIsPublishedRunsNothing`, `AFailedRankResolvesAndTheKeysStillWorkTheRowsOnScreen`, `TheCountWindowOpensAtTheKeystrokeAndARankSlowerThanItSpeaksAtPublication`, `ARankFasterThanTheCountWindowSpeaksTheCountWhenTheWindowRunsOut`, `TheSnapshotLoadsOffTheUiThreadAndAClosedPaletteTakesNothing`, `ARecordedInvocationIsWrittenOffTheUiThread`, `ASuccessfulInvocationRetiresThePaletteAtOnceAndItsRecordLeadsTheNextOpen`, `AnUnpersistedRecentsWriteIsLoggedThroughTheRealStore`, `APaletteOpenedPickerIsTheOneOpenModalWhileTheRecentsWriteIsParked` (Quick Open and Search, in the shipped shell), `TheLaneRunsWorkInHandOverOrderAndSkipsCancelledWaiters`, `TeardownWaitsForTheLaneAndNothingLandsAfterIt`, `ACommandThatTearsTheShellDownQueuesNoRecentsWrite`, `NothingThePaletteOwnsPublishesOrSpeaksInsideACommandsModalLoop`, `ACountStillInItsWindowIsNotSpokenInsideACommandsLoop`, `InsideACommandsLoopThePaletteTakesNoKeysAndATypedQueryRanksAfterAFailure`, `ACommandThatTearsTheShellDownAndFailsSaysNothing`, `ACurrentRankThatThrowsObjectDisposedResolvesLikeAnyFailure`, `ASupersededRanksFailureIsSilentAndUnlogged`, `TheUnsavedChangesPromptOnCloseHearsNothingFromThePalette`, `APromptInsideACommandKeepsThePaletteSealedUntilTheCommandReturns`, `AModalLoopOverTheShellSealsThePalette` (a message-box shaped loop, a common-dialog shaped loop, a thread-modal section that leaves the shell enabled, and a real WPF `ShowDialog`, in the shipped shell), `TheShippedClosePromptSealsThePalette` (the shell's own prompt, its native box alone replaced), `TheClosePromptsAnswerDecidesTheClose`, `ShellPromptOwnerCensus`, `WhenIdleObservesAFaultNobodyAwaited`, `TheTemplateChordThroughTheShellIsRefusedWhileAPaletteCommandRuns`, `ThePaletteChordThroughTheShellLeavesQuickOpenAloneWhileThePaletteIsSealed`, `WithThePaletteDismissedUnderItsRunningCommandTheShellTakesNothing` (Ctrl+Shift+N, the window's XAML Ctrl+S binding, the File menu's access key — the key and the mnemonic — a pointer press, and a double-click on the saved-queries list, in the shipped shell), `AGraphInTheShellNeitherPansNorZoomsUnderTheSeal`, `ShellSealAdmissionCensus`, `DisposingTheLifecycleShutsItsPaletteDown`, `TheShippedListTakesAWorkersPublicationOnTheDispatcher`.

*Addendum 2026-12-16 (#2096, the owner's call):* "nothing in the shell listens ahead of the routes" has one exception the owner granted on 2026-12-16. RestingPointerHold's read before a press is an `InputManager.Current.PreProcessInput` handler that, while a resting-pointer hold lasts on its thread, has WPF read under the pointer before WPF tests a press against a captured menu. `ShellSealAdmissionCensus` admits that one subscription and pins its handler and every part of its own code; any other hook stays refused. The owner accepted the risk the final Codex round recorded, and ended its loop at round 3: the read can raise a move that reaches the shell's move handlers ahead of the admission, as WPF's own reads already do, and nothing pins what those handlers may do (contract 40 AR-49's #2096 note; #2180).

**#1275 — the palette's lane state machine (codex rounds 2–6, 2026-09-27).** Written down so review can attack the model rather than the last diff; `CommandPaletteViewModel` is its only implementation, and `ShellModalLoopMonitor` the shell's only reporter of modal loops.

*State.* `S` ∈ {Closed, Open, ShutDown} (ShutDown is terminal), and two seal causes: **Invoking** — true exactly while a command the palette called is running, from T8's seal until the command returns or throws — and **ModalLoop** — true while the shell reports a thread-modal loop over it (T13/T14), whether or not the palette is open. **Sealed** = Invoking ∨ ModalLoop. `r` = the latest requested generation, `p` = the latest resolved one; pending ⇔ `p < r`. `P` = the publication — rows, sections, selection, published query, snapshot — written only by a publication and cleared only by a dismissal. `W` = the count window: none, or (generation, elapsed, token); a window whose count has been spoken is retired, so `W` present ⇔ a count is still owed. `resume` = whether the seal's end must rank again, set when the seal is applied and by typing while Sealed. The lane: one worker, FIFO, holding the open's snapshot load `L` (cancellable until it starts), rank(g) (cancellable until it starts) and record(id) (never cancelled).

*The seal* is applied when its first cause arrives: `resume` := pending ∨ `W` present; cancel rank(`r`)'s token; `p` = `r` := `r`+1; cancel `W` — the published list stays on screen. A second cause arriving while Sealed changes nothing. When the last cause ends: a successful command dismisses (T8 step 8); otherwise `resume` ∧ Open → T2 for the current query, and `resume` := false.

| # | Event | Guard | Effect |
|---|---|---|---|
| T1 | Open | vault open, `S` = Closed, not Sealed | enqueue `L`; clear query and selection, which is the palette's (P7 as amended by CB-34); arm the first-selection suppression; `S` := Open; T2 |
| T1′ | Open | `S` = Open (PD-2), not Sealed | clear query and selection, which is the palette's; re-arm the suppression; until this open publishes (T3) or its rank fails (T4), the rows on screen stay and T6 does nothing (CB-34); T2 (no new `L`) |
| T1″ | Open | no vault / `S` = ShutDown / Sealed | announce `CommandPaletteNeedsVault` / nothing / nothing (a re-open would clear the list under a running command or a prompt and rank inside it, and an open after a running command dismissed the palette would be torn down by that command's own success) |
| T2 | query change | `S` = Open, not Sealed | `r` := `r`+1; cancel rank(`r`−1)'s token; cancel `W`; non-empty query → open `W`(`r`) NOW; rank(`r`) waits for `L`, then joins the lane |
| T2′ | query change | `S` = Open, Sealed | keep the text; `resume` := true — no rank, no window |
| T3 | rank(g) returns | g = `r`, `S` = Open, not Sealed (on the owner thread) | `p` := g; `P` := g's rows; P7 against the CURRENT selection and its origin (CB-34: announced only when a query removed the reader's row, never for a move of the palette's own selection); count(g) speaks when `W`(g) has elapsed — at once if it already has |
| T4 | rank(g) or `L` throws — not a cancellation: an `OperationCanceledException` or `ObjectDisposedException` counts as one only when rank(g)'s own token was cancelled | g = `r`, `S` = Open, not Sealed (owner thread) | log; `p` := g; cancel `W`; `P` unchanged; a re-open's gap ends (CB-34), so the keys work `P` |
| T5 | rank(g) cancelled (its token was), or a failure whose T4 guard does not hold (superseded, closed, sealed, torn down) | — | nothing, and nothing logged |
| T6 | Up / Down / Home / End / Page / pointer select | `S` = Open, not Sealed, not in T1′'s gap | move over `P`'s rows (no-op when empty); the selection is the reader's (CB-34); announce it with its P8 reason, except a pointer press or a row that takes the keys, which are silent |
| T6′ | the same | `S` = Open, Sealed, or in T1′'s gap (CB-34) | refused; the palette's selection is re-asserted to the list; nothing said |
| T7 | Enter / row double-click | `S` = Open, not Sealed | rank(`r`) has returned and its T3 still waits behind input → that T3 runs first (owner decision, 2026-10-05); then `P` has a selection → T8 on it, at once; else nothing, silently |
| T8 | invoke(row) | not Sealed (one command at a time, none under a prompt) | P9: (1) focus the field; (2) unavailable → announce, stay open — no seal, since nothing before this verdict can pump; (3) Invoking := true, which applies the seal (it is always the first cause here); (4) run the command, which may pump nested frames and raise its own prompts (T13/T14 while Invoking holds change nothing); (5) Invoking := false, however it returns or throws; (6) T11 ran meanwhile (a window close does, synchronously) → nothing more: no announcement, no record; (7) failure → announce; if no other cause holds, the seal's end (`resume` ∧ Open → T2); (8) success → enqueue record(id), THEN T9 |
| T9 | Escape / dismiss | `S` = Open, Sealed or not (a command can dismiss the palette — a vault transition does) | clear `P`; cancel and release the snapshot and rank tokens; `p` = `r` := `r`+1; cancel `W`; `S` := Closed; raise `Dismissed` (the shell's focus hand-off) |
| T10 | record(id) runs | lane | persist; a throw or an unpersisted result is logged; no palette state is touched |
| T11 | Shutdown | not yet shut down | `S` := ShutDown; T9; cancel and release every token; `p` = `r` := `r`+1; wait ≤ 5 s for the lane to go idle (everything handed over so far, records included — the idle wait observes a last item that faulted, so none surfaces later as an unobserved task exception); a timeout is logged |
| T12 | count(g) posted | `W`(g)'s token live, `S` = Open, not Sealed | announce `PaletteFilterCount`; retire `W`(g) |
| T13 | a modal loop begins over the shell (the shell disabled, or `IsThreadModal`) | not already ModalLoop | ModalLoop := true; not Sealed before → apply the seal |
| T14 | the last modal loop ends (the shell enabled and not `IsThreadModal`) | ModalLoop | ModalLoop := false; not Sealed now (no command running) → the seal's end; a command still running keeps it Sealed until T8 step 5 |

The seal's generation advance and the not-Sealed guards of T3/T4 are independent locks — either alone keeps every in-flight result out — and so are its window cancel and T12's guard; the facts' mutations remove each pair. T13/T14's two inputs are each witnessed alone: the disabled shell by a message-box shaped loop (the shell's window disabled, never thread-modal), `IsThreadModal` by a thread-modal section that disables no window. The hosted facts raise no native dialog (#1298): CI's Windows session is non-interactive, a native message box or common dialog never becomes a visible window there, and a fact waiting to find and close one hangs. Each fact instead runs a nested dispatcher frame that raises the exact signals the round-4 probe measured for the native prompt it stands for — a message box disables its owner and never enters WPF's thread-modal state; a common dialog does both; a WPF `ShowDialog` stays real. The unsaved-changes prompt is the shell's own throughout: the lifecycle reaches it through its shipped binding and the shell maps its answer (Yes saves all and closes, No discards and closes, Cancel keeps the vault open — `TheClosePromptsAnswerDecidesTheClose`); only the native box behind it, `MainWindow.ShowUnsavedClosePrompt`, is replaced. That every box the shell raises is owned by it (I11) is pinned on the shell's semantic model by `ShellPromptOwnerCensus`; that the native prompts raise the signals measured is the recorded limit (contract 40 AR-47).

*Keys by state* (the shell routes palette keys only while `S` = Open):

| State | Typing | Arrows, Home, End, Page | Enter | Escape |
|---|---|---|---|---|
| Open, nothing published (`L` or the first rank in flight) | T2 | no-op | no-op, silent | T9 |
| Open, published and current (`p` = `r`) | T2 | T6 over `P` | T7 on `P`'s selection; no-op on zero matches | T9 |
| Open, published and pending (`p` < `r`) | T2 (supersedes) | T6 over `P` — the rows on screen; in T1′'s gap, refused (T6′) | rank(`r`) returned but not yet published → its T3 runs, then T7 on its selection; rank(`r`) still running → T7 on `P`'s selection, at once, and the pending rank is then discarded | T9 |
| Open, Sealed — keys arrive only from a loop that neither is modal to the shell nor disables it (a command's own nested frame); a modal loop disables the shell, so none arrive during one | taken by the shell, nothing typed (T2′ for a query change that arrives otherwise) | taken (T6′ backs it) | taken | T9 |
| Closed, Sealed — Escape dismissed the palette under its running command | taken | taken | taken | taken |
| Closed / ShutDown | — | — | — | — |

The shell applies the rule at its edge (I3): while Sealed, open or closed, the window's one admission check (`MainWindow.SealTakes`) takes every key, key release, text input, pointer press, wheel turn, mnemonic and the double-click WPF rebuilds from a taken press before any route in the shell sees it — Escape excepted, which reaches T9 while the palette is open. So none of the shell's own routes acts under the seal: its chords (Ctrl+Shift+N's template picker, Ctrl+Shift+P, Ctrl+Shift+F, Ctrl+O, the sheets' keys), the window's XAML input bindings (Ctrl+S, Ctrl+W…), the menu (access keys, menu mode, clicks), context menus, double-click activation (the saved queries, the panels' lists) and wheel pan and zoom. Two input families stay outside the check (contract 40 AR-49): pointer motion — a drag that outlived the seal's start can still pan the graph, hover popups can still update — and input inside an already open popup or context menu, which is its own window and never traverses the shell's handlers. Both need a gesture or popup that survives into the seal and a loop that leaves the shell enabled under it.

*Addendum 2026-11-27 (plan 47 CB-38, #1695; the owner's CD26, 2026-11-16).* A touch's own events and a drop from another app join the routes above. The window, and each modeless window it owns (`ShellSeal.Admit`), takes `PreviewTouchDown`, `PreviewTouchMove` and `PreviewTouchUp`, and `PreviewDragEnter`, `PreviewDragOver` and `PreviewDrop`, through the same check, and the check sets a taken drag's effect to None, so the source is told nothing moved: OLE then sends DragLeave and no Drop, and `DoDragDrop` returns None. A touch pans a list from its own `TouchDown`, and a drag it pans promotes no press, only `PreviewMouseMove`; a window a modal prompt disabled still receives an OLE drop; so the press gate saw neither. Pen input is promoted to the pointer routes and starts no manipulation, so a pen tap or drag needs no take of its own; a pen flick is not taken, one of the three known exclusions with window activation and an application command (the table below, #2086), and `ShellSealAdmissionCensus` refuses any stylus handler in the shell, since the seal takes no stylus preview. The probe behind this ran on 2026-11-26 at `main` 20f7a8ab (its tables are in the CB-38 PR). The facts: `ShellOwnedWindowProbeTests` (the `touch-drag` row, `AReadingTableUnderAPromptThatDisablesTheShellPansNothingByTouch`, `AReadingTableUnderTheSealTakesADrop`), `CommandPaletteTests.ASealedTouchDragPansNoShellList` and `ASealedDropLandsNothingAndTellsTheSourceNone`, and the interactive `ARealTouchPanAndTheNextTap` and `ARealDropUnderAPromptLandsNothing`, which drive real touch and a real OLE drop and skip where a desktop refuses real input (#1680). `ARealTouchPanAndTheNextTap` runs only where WPF in its test process has registered the injected touch device, which stays registered for the process: run alone it had, and in an 851-fact run it had, but in short runs where a fact with a shell window ran just before it no thread of the process had, and the fact then skips on that in-process cause, not as a #1680 skip. It is run alone as well as in the whole run.

Every route into the shell, taken or not:

| Route | Taken or recorded | Where | Reach | Register |
|---|---|---|---|---|
| Key down | taken | the window's key route, its first statement; each owned window | every key, chord, input binding and menu mode, Escape on an open palette aside | I3; contract 40 OD-8 |
| Key up | taken | the window; each owned window | the Apps key's context menu, which opens on the release | I3 |
| Text input | taken | the window; each owned window | text that arrives without a key | I3 |
| Pointer press and release | taken | the window; each owned window | buttons, menus, context menus, list rows | I3 |
| Wheel | taken | the window; each owned window | a graph's pan and zoom, a list's scroll | I3; OD-8 (codex round 7) |
| The double-click WPF rebuilds from a taken press | taken | one class handler per double-click event on `Control`, past handled | double-click activation (the saved queries, the panels' lists) | I3; OD-8 (codex round 7) |
| Mnemonic | taken | the access-key gate, past handled; each owned window | menu and label access keys | I3 |
| A routed menu command | taken through the routes above | the key, press or mnemonic that raises it | every menu item | I3 |
| Touch, its own events | taken | `PreviewTouchDown`, `PreviewTouchMove` and `PreviewTouchUp` on the window and each owned window | a new pan of the outline list, a Bases grid and the reading table, each of which pans from the touch's own events | this addendum |
| Touch, its promoted press | taken | as a pointer press | a tap, and press-and-hold's right-click | I3; this addendum |
| Pen | taken through promotion | as a pointer press | a pen tap or drag; pen starts no manipulation | this addendum |
| A drop from another app | taken, the source told None | `PreviewDragEnter`, `PreviewDragOver` and `PreviewDrop` on the window and each owned window | text into the editor or a field, under a prompt too | this addendum |
| Escape on an open palette | acts by design | the shell's window | dismisses the palette | T9 |
| A second launch, or a vault from the jump list | parked | `ExternalActivationMustWait` | opens a vault once the seal lifts | contract 40 AR-48's WB-9 addendum; `MainWindowHandoffTests` |
| Pointer motion, pen hover | not taken, recorded | none | a drag that outlived the seal's start, hover popups | contract 40 AR-49 |
| A pointer drag or a touch pan that began before the seal | not taken, recorded | none | runs on, a touch pan's inertia included. An editor drag already running when a prompt or a command begins waits inside it: OLE's drag loop runs again only once the prompt's loop or the command returns, and the seal lifts as that loop ends, so the drag drops, and a Move onto another app removes the dragged text from the note, only after the seal. A press made before a prompt starts no drag under it: Windows sends `WM_CANCELMODE` to the window it disables, WPF releases the capture, and the editor drops its pending drag. Only in a command's own nested frame, which no shipped command pushes (contract 40 AR-48), does the shell stay enabled, so that a press made before the seal can start a drag under it and a Move onto another app removes the text under the seal (from AvalonEdit 6.3.1's and WPF's source, not measured) | contract 40 AR-49 and its CB-38 note |
| Input inside a popup or context menu | not taken, recorded | the popup's own window | the popup's own keys and clicks | contract 40 AR-49 |
| UI Automation pattern and range calls (Invoke, Toggle, SelectionItem, ExpandCollapse, Value, RangeValue, Scroll, ScrollItem, Window, and the canvas's VirtualizedItem.Realize and ItemContainer search), and `SetFocus` | not taken, a standing exclusion | none: no input route carries them | invokes and toggles; selects and expands; sets a value or a range; scrolls and pans a list or the board, and brings an item into view; moves, sizes or closes a window; realizes a canvas item and finds one; moves the keys and selects a row | PR-6 and its amendment of this date (CD26) |
| Text a TSF service writes: voice typing, handwriting, and, not measured, the touch keyboard's and the emoji panel's text | not taken, recorded | WPF's text store | the focused field | contract 40 AR-48 |
| Closing the window | not taken, deliberately | none | the shell's close, which the palette models | contract 40 AR-48; T8 step 6, T11 |
| The title bar's non-client input: dragging, double-click, the system menu, Snap Layouts on maximize | not taken, recorded | Windows' non-client handling, and the title bar's reviewed HWND hook | moves, sizes and snaps the window | `ShellSealAdmissionCensus`, its HWND hook inventory |
| Timers and watchers | not input | none | no input of the reader's | none |
| Window activation | not taken, a known exclusion (the owner, 2026-11-27); #2086 | none: a sealed press, tap or Alt+Tab activates the other window | moves the keys between the shell and the reading table it owns, to the element WPF restores there, and runs nothing; under a message box or a common dialog the table stays enabled, so a press or a tap on it pulls the keys out of the prompt into a window where every key is taken (not measured under a prompt) | CB-38 step 0, row P12 |
| A pen flick | not taken, a known exclusion (the owner, 2026-11-27); #2086 | none: WPF scrolls the element under the pen by a page once the flick passes its preview unhandled | the shell's window only in a command's own nested frame, which no shipped command pushes (contract 40 AR-48), since Windows drops stylus input to a disabled window; and the reading table the shell owns under a message box or a common dialog, which leave it enabled (inferred from WPF's source, not measured) | CB-38, from WPF's source, not measured |
| An application command (`WM_APPCOMMAND`: a keyboard's Undo or Paste key, a pen flick; the keyboard case not measured) | not taken, a known exclusion (the owner, 2026-11-27); #2086 | none: WPF raises it on the focused element outside the window's previews, and `CommandManager` runs it | the shell's window in a command's own nested frame; and the reading table the shell owns while it has the keys under a message box or a common dialog, which leave it enabled (inferred from WPF's source, not measured) | CB-38, from WPF's source, not measured |

*The owner's answer, 2026-11-27 (plan 47 CB-38, Call 9), verbatim: "Record, and file an issue".* Window activation, a pen flick and an application command are known exclusions of the seal: none is taken, each is recorded in the table above and in contract 40 AR-48's CB-38 note, and #2086 tracks closing the three, each to be measured before any take is designed.

*Corrections, 2026-11-27 (CB-38, from the probe of 2026-11-26).* Four earlier statements are corrected here; each stands as written.

1. The keys-by-state row for Open, Sealed says "a modal loop disables the shell, so none arrive during one". Keys and pointer input do not arrive, but a drop does: a window a modal prompt disabled still receives an OLE drop, and WPF routes `PreviewDragEnter`, `PreviewDragOver` and `PreviewDrop` through its tree. Under a real `ShowDialog` the shell owned, a drop of text landed in the Markdown editor and `DoDragDrop` returned Move; the Files filter field took DragEnter and DragOver. A message box or a common dialog disables only its owner and leaves the reading table the shell owns enabled, so a touch reaches the table under one; a WPF dialog disables every window on the thread, the table included. A real touch panned the table six rows under the seal (a thread-modal section that disables no window; touch under a real prompt was not measured). Both are taken since CB-38.
2. Contract 40 AR-48 says four paths stay outside the seal, and that under a prompt only automation calls and the handoff can arrive. A drop arrives under a prompt, and a touch reaches the reading table under a message box or a common dialog (item 1). Touch and a drop are taken now; window activation, a pen flick and an application command were found outside the seal and are known exclusions by the owner's answer of 2026-11-27, "Record, and file an issue" (the table above; #2086).
3. Contract 40 AR-48's WB-15 note says "#1694 is the guard for every control". #1694 ended as won't-do by the owner's CD26 (2026-11-16): UI Automation pattern and range calls and `SetFocus` stay outside the seal as a standing exclusion (PR-6's amendment of this date).
4. I3's invariant sentence below and the paragraph above on the rule at the shell's edge say that no input the shell's window routes acts under the seal. Read them with this addendum's table: the window also routes a pen flick and an application command, and nothing takes either (known exclusions, #2086).

*Correction, 2026-11-27 (CB-38, from its merge review).* The addendum's last sentence, "It is run alone as well as in the whole run", names a practice no workflow or script carries out: nothing in the repository runs `ARealTouchPanAndTheNextTap` alone. It runs in a local whole run under the desktop lock, and it skips on the hosted runners (#1680).

*Correction, 2026-12-08 (#2113).* The addendum names the interactive `ARealTouchPanAndTheNextTap` and `ARealDropUnderAPromptLandsNothing` after `CommandPaletteTests`' two hosted facts, as facts of that class. They are now `CommandPaletteRealInputTests.ARealTouchPanAndTheNextTap` and `CommandPaletteRealInputTests.ARealDropUnderAPromptLandsNothing`, in the collection that runs after every other fact (`DesktopInputCollection`), so in a local whole run they run at its end. `CommandPaletteTests.ASealedTouchDragPansNoShellList` and `ASealedDropLandsNothingAndTellsTheSourceNone` stay where the addendum names them.

*Addendum 2026-11-28 (plan 47 CB-38b, #1665; the owner's CD27, and the owner's answer of 2026-11-28, "Only while you are in it (Recommended)").* The editor popover is a modal surface while the keys are inside it (contract 40, CB-38b's section). It paints beneath every overlay, and the palette's admission answers it with Open, as each of the other seven tables does: Ctrl+Shift+P opens the palette over the popover, and a palette dismissed without running a command gives the keys back to the popover. The popover raises no modal loop and runs no command, so it never seals the palette (T13, T8).

*Invariants.* **I1** `p` ≤ `r`; not open ⇒ `p` = `r`; Sealed ⇒ nothing is pending that could publish (the seal advanced `p` = `r`, and no new request is made while Sealed); every generation resolves (T3/T4) or is superseded (T2, the seal, T9, T11), so pending never outlives its work. **I2** `P` is written only on the owner thread, only for the latest generation, and never while Sealed. **I3** The keys and Enter act only on `P` — what is on screen — and not while Sealed; while Sealed, open or closed, no input the shell's window routes — a key, its release, text, a pointer press, a double-click, a wheel turn, a mnemonic, and so no key binding, menu or context menu — acts anywhere in the shell except Escape on an open palette (T9), and one check, the shell's seal admission, decides that for every route (pointer motion and input inside an already open popup are outside it — contract 40 AR-49); Enter runs a published row: `P`'s selection, or, when rank(`r`) had returned but its T3 still waited behind input, the selection that T3 publishes first (owner decision, 2026-10-05: a typed-ahead Enter acts on the query it follows); Enter never waits for a rank still running, and one command runs at a time, none under a prompt. A modeless window the shell owns — today the reading table grid — admits each of these routes through the same check (`ShellSeal.Admit`, then `MainWindow.SealTakes`) — an Escape there is taken like any key, since T9 dismisses an open palette from the palette's own window only; a modal dialog the shell owns is the prompt the seal waits on and is not sealed (WB-15, #1307). **I4** count(g) speaks at most once, only if g published as the latest and `W`(g) was never cancelled, no earlier than the later of the keystroke + 150 ms and g's publication, only while open and not while Sealed. **I5** Selection announcements come from user moves (T6) and P7 changes at publication (T3) only — none while Sealed, none for the first selection after open, at most one per publication (R-11). Since CB-34 (the owner, 2026-11-23: "Silent follows (Recommended)") the one at a publication is only the replacement for the reader's row a query removed; a move of the palette's own selection is never announced. **I6** While any modal loop runs over the shell, and while a command the palette ran is running, nothing the palette owns publishes, changes or speaks; it may stay visible beneath a prompt for as long as that loop runs (P9's allowance for a command that fails; the close prompt's Cancel returns the user to it), and outside those, at most one modal surface is open between dispatcher turns — a successful command retires the palette the moment it returns. **I7** Lane FIFO: record(id) precedes every later lane item — the next open's `L` (the next open sees the recent) and T11's idle wait (the recent is written before the source is disposed). **I8** After T11 nothing publishes, speaks, opens or joins the lane — including the rest of an invocation that T11 interrupted — and the command source is disposed only once the lane is idle (or the logged budget ran out). **I9** A recents write that fails or does not persist is logged and never reaches the user; the in-memory list still moves (P11). **I10** Each seal cause is bracketed by what raised it — Invoking by the command call (a `finally`), ModalLoop by the shell's own window state and WPF's modal count, which every dialog restores as it ends — so the palette cannot stay sealed; when the seal lifts with the palette open, the list and the count are consistent with the typed query. **I11** Every prompt the app raises is owned by the shell or pushes WPF's thread-modal state, so T13 fires for it: message boxes pass the shell as owner (an owned box disables it even when the shell is not the active window), and the common and WPF dialogs are thread-modal whatever their owner. No box is ownerless: the owner-taking helpers take a non-nullable owner that every caller hands the shell, and the view model's own prompt seams show no box outside a shell (its history alert is dropped, its export-scope question cancels) — the shell installs the owned ones.
