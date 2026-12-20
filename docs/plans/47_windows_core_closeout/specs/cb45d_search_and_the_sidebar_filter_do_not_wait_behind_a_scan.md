# CB-45d: search and the sidebar filter do not wait behind a scan

Issue: #1718 (`Closes #1718`; the last phase of CB-45's design, #2042; plan `:751`, `:774`). Size M. Lanes: rust, windows (in full: a `crates/` change), swift (the twins). AT: an NVDA spot check, base and head. Wave: C18, Principal B, beside CB-18 (Principal A). Decision: CD34. Review: a red team on this spec, the lead's rulings on the Calls and the owner's answer to the owner's question below, then the build, a red team on the diff, Codex rounds until it approves, Codoki and the lead's merge.

Written 2026-12-19 by Principal B against `main` at dada884f (`git fetch` showed no move). Nothing in this spec changes product code. Every repository file was read from `origin/main` with `git show`. Two read-only Opus workers read the Windows host and the Mac host and the CLI; their reports are folded in below and each citation they gave that this spec leans on was read again.

**State on 2026-12-20, delivered.** The core half, the Windows twins and the Swift twins are built (see "What delivery changed", the "Diff red team record" and the "Codex record" at the end, which say where the build departed from this spec). The paragraphs below are the states the spec was written and ruled in; they are kept as the record.

**State on 2026-12-19, evening.** The owner answered the question and the lead ruled the Calls (see "Rulings"). Space came back on C:, and the core probes 0a to 0d have run (see "Step 0 results"); Call 4 goes back to the lead with them. The desktop is still reserved, so 0e to 0h wait. The paragraph below is the state the spec and its red team were written in.

**State of step 0 when written.** Drive C: filled to 0 bytes free on 2026-12-19 while this spec was written, and the desktop serves the owner's home-only CI. So no cargo build, no dotnet run and no NVDA pass could run. Every run step 0 owes is listed in "Step 0" with its command shape and marked **waiting for space** (core probes, which need a cargo build) or **waiting for the desktop** (Windows holds and NVDA). What stands in for them until then is measured evidence from earlier phases on the same code, cited where it is used. No product code is written before the core probe has run.

The design is `docs/plans/47_windows_core_closeout/specs/cb45_reads_do_not_wait_behind_a_scan.md`, cited "the design §n". CB-45c's spec (`docs/plans/47_windows_core_closeout/specs/cb45c_the_files_tree_and_tag_tree_do_not_wait_behind_a_scan.md`; when this spec was written it was only in the principal's working notes) is cited "CB-45c". `S` is `crates/slate-core/src/session.rs`, `RS` is `crates/slate-core/src/session/read_seat.rs`, `SD` is `crates/slate-core/src/search_db.rs`, `ST` is `crates/slate-core/src/session/tests`, `U` is `crates/slate-uniffi/src/lib.rs`, `W` is `apps/slate-windows/src/SlateWindows`, `T` is `apps/slate-windows/tests/SlateWindows.Tests`, `M` is `apps/slate-mac/Sources/SlateMac`, `MT` is `apps/slate-mac/Tests/SlateMacTests`, `E` is this chunk's folder in the principal's working notes, outside the repository. "The reader" is the person using Slate. "The read connection" and "the read seat" are CB-45b's.

## In brief

- Three reads still take the session's one connection and wait for a scan: `full_text_search` (`S:10690-10698`), `filter_files` (`S:7227-7246`) and `untagged_files` (`S:7251-7255`). Each becomes a closure the read seat runs (`read_indexed`, `RS:326-332`), as CB-45c's nine reads did. No new connection, no new read path.
- **No FFI change.** `filter_files` gains no cancellation token across the FFI, and `crates/slate-uniffi/src/lib.rs` is not edited (Call 3, with the reason). CB-45d does not join the plan's `lib.rs` row.
- **No Windows or Mac product file changes** under the recommended answers. The Windows and Swift edits are test files. So CB-45d shares no product file with CB-18.
- On Windows the search and the filter already run off the UI thread, so nothing freezes today; they show "Searching" or "Filtering files…" until the scan ends. After the move they answer at once. On the Mac the sidebar filter calls core synchronously on the main actor (`M/Sidebar/SidebarFilterModel.swift:72-73, 359-360`), so today typing in the filter during a scan freezes the window until the scan commits; after the move it does not.
- The price is the design §5's: during a scan the answers are the index as of the last commit. The sidebar filter on Windows speaks the count from before the scan at once and, when the scan's changes arrive and the total changed, the corrected count: two counts where one was spoken. An open search keeps the rows and the count from before the scan until the reader edits the query or reopens the overlay; no host re-runs an open search, and opening one of its results speaks the snippet the index held before the scan. A filter typed while one of Slate's own changes runs (a delete, an import) speaks the count from before the change, and the change's own sentence then silences the corrected count. All three are in the owner's question.
- One cost is against main, not against the wait: search and the filter now share the one read connection with Quick Open and the tree, which on main never wait for a search (Call 4). Its size waits for step 0's numbers.
- #1718 closes: Quick Open (CB-45b), the tree, the directory pages and the tag tree (CB-45c) and search and the filter (here) are every read the issue names.

## Drift check

Lines at dada884f.

| Claim | Where | What the tree says |
|---|---|---|
| CB-45d moves `full_text_search`, `filter_files`, `untagged_files` | the design, CB-45d's row | Holds. All three still lock `self.conn` (`S:10696`, `S:7244`, `S:7253`) |
| `filter_files` takes no token (`lib.rs:958-965`) | the design, CB-45d's row | Holds; the lines moved: `U:1017-1046` (`filter_files`), `U:1072-1080` (`untagged_files`), `U:2262-2271` (`full_text_search`, which takes `Arc<CancelToken>`) |
| `full_text_search` checks its token between rows only | the design | Holds on main: at entry (`SD:123`) and per row (`SD:230`, `:331`, `:369`). The wait for the mutex at `S:10696` is a plain `lock()`, so a cancelled search waits out the scan first |
| The tree's publication re-runs an active filter (`TreeOperations.cs:640`) and the re-run speaks `FileListCount` when the total changed (`Filter.cs:497-540`) | the design §5 | Holds; both moved (CB-40, CB-41): `ScheduleFilter(automatic: true)` is `W/FilesSidebarViewModel.TreeOperations.cs:741`, in `ApplyTreeRefresh`; the count is `ApplyFilterOutcome`, `W/FilesSidebarViewModel.Filter.cs:708-743`, de-duplicated on (query, scope, total) at `:731-741` |
| An open search is not re-synced; its count is `SearchResultsSummary` (`SearchOverlayViewModel.cs:868-872`) | the design §5 | Holds; moved to `W/Search/SearchOverlayViewModel.cs:921-926`. R-9's surfaces are the tree, Quick Open, reading, history, Bases and the graph (`W/VaultLifecycleViewModel.ChangeFeed.cs:15-23`); search is not one |
| The statement-class helper counts the main connection only; CB-45d teaches it the read connection | the design §9; C16's notes | Done already by CB-45c: `counting_statements` (`ST/common.rs:662-704`) hooks the read connection through `with_read_connection_for_tests` (`RS:663-673`) before a flow runs. The search flow is `ST/statement_class.rs:368-402`, the filter flow `:435-490`; no flow drives `untagged_files` |
| The read function and its seams | C16's notes | Hold: `read_indexed` (`RS:326`), `read_indexed_from` (`RS:344`), the 250 ms seat bound (`RS:28`), `ReadEvent`, `hold_read_seat_for_tests`, `disable_read_connection_for_tests` (`RS:677-693`) |
| AR-85: "Choosing a tag applies its filter, whose list still waits for the scan (CB-45d)" | contract 40 `:108` | Holds on main. CB-45d ends that wait; AR-85 is not edited, and the new AR row says so |
| Windows has an Untagged list | assumed by the design's "each read with a consumer on that host" | Windows has no `UntaggedFiles` call (grep of `W` and `T`). `untagged_files` has Mac consumers only |
| A Windows fact pins the tag's filter waiting for the scan | found | `T/FilesRegionLandingTests.ReadConnection.cs:94-160` (CB-45c's W8): its comment at `:129-131` says the tag's filter reads on the session's connection, so its results land after the scan. CB-45d makes that false; W8 is rewritten (Facts, W5) |

## Step 0

### What is already measured on this code (earlier phases; not rerun)

- **The wait on main.** The design's step 0 (10,000 notes, 02fbd37f): `full_text_search`, vault scope, idle 0.6 ms (median of 15); issued at a scan's first file it returned after 481 ms (unchanged rescan), 695 ms (100 notes changed) and 5,033 ms (every note changed), within 40 ms of the scan's end each time. `SD` has no commit since 02fbd37f (`git log 02fbd37f..origin/main -- crates/slate-core/src/search_db.rs crates/slate-core/src/sidebar_filter.rs` is empty), and `S:10690-10698` still locks `self.conn`.
- **Search on a read-only second connection.** The design's step 0: `search_db::full_text_search` on a connection opened `SQLITE_OPEN_READONLY` answered in 0.8 to 1.9 ms at each of four points of a parked scan (pre-scan rows before the commit, the scan's rows after it). That connection was the probe's, not `open_reader`'s.
- **Every session read behind a parked scan waits for the park.** CB-45c's 0a: eleven reads, each 1.51 to 1.60 s behind a 1.5 s park on main, each 2 to 18 ms on the read seat.
- **The filter's budget.** FL4-1 (#662) set 50 ms at 10,000 files for `filter_files` (`crates/slate-core/benches/scan_bench.rs:685-720`). It is a budget, not a measurement on this desktop. `filter_files` and `untagged_files` have never been timed behind a scan.

### Owed before any product code

Each is a probe in the chunk's own worktree and target dir (`C:/dev/slate/target-plan-47-cb45d`), untracked, kept in `E`, never committed.

| Run | What it measures | State |
|---|---|---|
| | **0a to 0d have run: see "Step 0 results" below. The States in this table are as they stood when the spec was written.** | |
| 0a | On main, `full_text_search` (vault, folder, tag with a query, tag with none), `filter_files` (a name term, mixed terms, a tag scope, a folder scope) and `untagged_files`, each issued behind a scan parked for 1,500 ms at `"file"` and at `"maintenance"` (`scan_point_test_hook`), three runs each. Expected by reading: each returns when the park ends, with the scan's rows | waiting for space |
| 0b | The trial patch (the three bodies as closures of `read_indexed`): the same reads answer while parked, served by the read connection (`ServedByReader`), with the pre-scan rows at `"file"` and the scan's at `"maintenance"`. Then the existing facts on the trial: `cargo test -p slate-core --release --locked --lib -- search sidebar_filter statement_class read_connection` and `--test sidebar_filter_exec --test tag_tree_exec`, with every failure listed. This is the run that shows whether an FTS5 `MATCH`, `snippet` and `bm25` over the external-content table (`migrations/006_fts5.sql:38-43`) run on `open_reader`'s connection (the red team ran all three on a read-only connection of SQLite 3.50.4, in memory and not in WAL, with no refusal). The damaged-cache facts (`ST/search.rs:146-217`) are run with the read log taken, to see the `Retired` event of design 3 | waiting for space |
| 0c | How long each read holds a connection, idle, on main and on the seat, at 10,000 notes (small and 4 KB), median of 15: a search every note matches (`lorem`), a search few match, a folder scope, a tag listing; the filter's name term and mixed terms; untagged. The read connection's page cache is 512 pages against the session's 4,096 (`crates/slate-core/src/db.rs:366`, `:488`), so the seat's figure can be the larger. It is read against the seat's 250 ms bound and the filter's 50 ms budget | waiting for space |
| 0d | Contention, on main and on the trial: one thread searches `lorem` in a loop while another issues 200 `list_dir_children_page` calls, 200 Quick Open ranks and a pinned tree walk. Per read: its latency (median and worst) and, on the trial, the count served by main with `SeatBusy`. Then the same with a scan parked. On main none of those reads waits for a search; the difference is Call 4's cost. CB-45c left "how often the seat is held past its bound" unmeasured (its red team's M2) | waiting for space |
| 0e | Windows, on main: a filter typed, and a search run, under CB-45c's `HeldScan` (`T/FilesSidebarReadConnectionTests.cs:397-467`); each lands only after the release. These are the twins' red runs | waiting for the desktop |
| 0f | NVDA, base (main's Release app) and the trial build: the sequences in "Expected NVDA phrases" | waiting for the desktop |
| 0g | Each kind (i) consumer against a path the scan removes, on a stale filter row: arrow onto it, Enter, Copy path, Reveal, Pin, Add shortcut, Rename, Delete, Duplicate, Copy wikilink; and Enter on a stale search result, and on a result whose note the scan rewrote. The commands are the tree's (`SelectedNode`), which CB-45c ran against a removed path for its tree rows; each is run again here from a filter row. The Mac's are not run (no Mac): they go on #1954 and in the PR as `not delivered` | waiting for the desktop (part of 0f) |
| 0h | Windows, on main and the trial: which of Slate's own changes can meet a typed filter (the change running off the window's thread while the filter field takes keys). CB-45b's step 0 found, for Quick Open, that the trash of a file or folder and a batch trash can and a batch move cannot (AR-84). For each that can: what is spoken, base and head | waiting for the desktop |

### Step 0 results, the core probes (run 2026-12-20)

The probe is `E\cb45d_probe.rs`, a test module added to `ST` in the chunk's worktree (`claude/plan-47-cb45d`, cut from dada884f), never committed. The trial patch is `E\apply-trial-0b.py` (the three bodies as closures of `read_indexed`; `sidebar_filter_impl` takes `&plan`). One build at a time, in `C:/dev/slate/target-plan-47-cb45d`. Command: `cargo test -p slate-core --release --locked --lib cb45d_probe_<x> -- --nocapture --test-threads=1`. Output: `E\probe-base-{a,b,c,d}.txt` (main) and `E\probe-trial-{a,b,c,d}.txt`. The base files of a, b and d each miss their first printed line (the output filter anchored at the line's start, and the test harness prints the test's name before it); the trial files are whole.

**0a, on main.** 1,000 notes, the outside changes of the probe (40 tagged notes and 3 untagged ones added, 30 removed, a folder and its tag removed, 30 renamed, 20 retagged), a rescan parked for 1,500 ms. Ten reads (search: vault twice, a folder, a tag with a query, a tag with none; the filter: a name, mixed terms, a tag scope, a folder scope; untagged), two park points, three runs: **none of the 59 recorded runs answered during the park.** Each returned 1,568 to 1,602 ms after it was issued at `"file"` and 1,501 to 1,516 ms at `"maintenance"`, with the scan's rows. So the filter and the untagged list wait for a scan as search does; that had not been measured before.

**0b, on the trial.** The same 60 runs: **60 of 60 answered during the park, in 0 to 2 ms, each served by the read connection** (`ServedByReader`, no fallback). At `"file"` every answer equals the answer from before the outside changes; at `"maintenance"` every answer equals the answer after the scan. FTS5's `MATCH`, `snippet` and `bm25` over the external-content table run on `open_reader`'s connection in WAL: the open question of this spec's "Not verified" list is closed.

- Existing facts on the trial: `cargo test -p slate-core --release --locked --lib -- search sidebar_filter statement_class read_connection final_sigma untagged filter --skip cb45d_probe`: 134 passed, 0 failed (`E\trial-facts-lib.txt`). `--test sidebar_filter_exec --test tag_tree_exec`: 18 and 29 passed, 0 failed (`E\trial-facts-exec.txt`). The whole lib suite: 2,831 passed, 0 failed, 16 ignored, in 1,157 s (`E\trial-facts-lib-whole.txt`).
- A damaged full-text index (the damage of `ST/search.rs:150-172`). Main: each search answers `Db` ("fts5: corruption found …"), and the read log is empty. Trial: the first search answers the same `Db` error and logs `Retired { generation: 1 }` then `ServedByMain(ConnectionFailed)`; the tree read after it, and the next two searches inside the same second, are `ServedByMain(OpenSpacing)`. So design 3 is as written, with one correction to its wording: a search retires the read connection once per reopening, not once per search; inside the one-second spacing every seat read runs on the session's connection.

**0c, how long each read holds its connection.** 10,000 notes, idle, median of 15 after one warm-up run, in ms. "Session's" is the same binary with the read connection disabled; main's own figures agree within noise.

| Read (rows) | 200 B notes: session's | read connection | 4 KB notes: session's | read connection (worst) |
|---|---|---|---|---|
| search `lorem`, every note (10,000) | 19.0 | 27.0 | 123.4 | 126.4 (198) |
| search `lorem ipsum dolor` (4,409; 10,000) | 11.2 | 19.4 | 199.4 | 200.2 (244) |
| search `zebraword`, 1 note in 100 (100) | 0.20 | 0.21 | 1.11 | 1.11 |
| search, folder `f1` (1,000) | 2.5 | 6.3 | 12.6 | 15.5 |
| search, tag `t1` with a query (1,286) | 4.6 | 9.7 | 18.1 | 20.8 |
| search, tag `t1` with none (1,286) | 2.2 | 5.8 | 2.3 | 5.7 |
| filter, a name (1,000; a page of 500) | 10.3 | 19.7 | 10.4 | 17.4 |
| filter, a name every note has (10,000) | 15.4 | 24.9 | 42.0 | 43.0 (58) |
| filter, mixed terms (1,000) | 10.2 | 20.1 | 10.4 | 18.4 |
| filter, tag scope (1,286) | 6.4 | 13.2 | 6.1 | 12.8 |
| filter, folder scope (1,000) | 1.3 | 1.5 | 1.3 | 3.7 |
| untagged (1,000) | 4.3 | 9.6 | 3.5 | 11.2 |

- Every read is under the seat's 250 ms bound at 10,000 notes. The margin is thin for one case: a search of several words every note has, over 4 KB notes, holds its connection for 200 ms (worst 244 ms on the read connection; one run of 339 ms on main). Its time grows with the text matched, so a vault twice that size passes the bound.
- The filter is inside FL4-1's 50 ms budget at the median on both connections (43 ms for the widest), with single runs above it (58 ms).
- A read through the seat costs 1 to 10 ms more than on the session's connection for the short reads. The reads CB-45b and CB-45c moved show the same on main (the tag tree page: 6.8 ms on the read connection, 5.2 ms on the session's). Its cause was not isolated (the read connection has 512 cache pages against 4,096, a transaction around the statement, and the progress handler).

**0d, what the reads already on the seat pay beside a search.** One thread runs `full_text_search("lorem", Vault)`; another runs rounds of one `list_dir_children_page`, one Quick Open rank and one `tag_tree_page` of 5 (a first page, then pinned continuations). "Paced" is one search every 150 ms, the overlay's debounce, which is what a reader typing produces; "back to back" is searches with no pause, which no host issues (both hosts debounce and cancel the search before). With a scan, the rescan is parked at its first file for 3,000 ms. Worst latency per read, in ms; medians are unchanged from the baseline in every paced row.

| 4 KB notes | directory page: worst | Quick Open rank: worst | tag page, first: worst | tag page, pinned: worst | reads served by the session's connection |
|---|---|---|---|---|---|
| main, no scan, paced | 0.9 | 58 | 11 | 7.9 | 0 of 600 |
| trial, no scan, paced | 165 | 56 | 10 | 191 | 0 of 600 |
| main, scan parked, paced | 1.4 | 61 | 12 | 10 | 0 of 144 |
| trial, scan parked, paced | 144 | 54 | 131 | 172 | 0 of 108 |
| main, no scan, back to back | 14 | 88 | 28 | 26 | 0 of 600 |
| trial, no scan, back to back | 251 | 307 | 259 | 11,375 | 449 of 600 by `SeatBusy`, 129 pinned to it after |
| main, scan parked, back to back | 1.6 | 60 | 12 | 8.4 | 0 of 150 |
| trial, scan parked, back to back | 3,543 | 303 | 259 | none ran | 3 of 3 by `SeatBusy`; the round ended with the park |

With 200 B notes the paced rows are the same shape with smaller numbers (trial, no scan: worst 0.6, 53, 31 and 27 ms; scan parked: 21, 53, 8 and 47 ms; 0 reads on the session's connection), and the back-to-back rows the same as above (251, 316, 259 and 7,250 ms; 358 of 600 by `SeatBusy`; with a scan parked the first read waited 3,495 ms).

What the numbers say:

- **Beside a search a reader types, a read already on the seat waits for at most that one search**: up to 165 to 191 ms at 4 KB, 21 to 47 ms at 200 B, where on main it waits for nothing. No read fell back to the session's connection, with or without a scan, so none met the scan's wait. The medians did not move.
- **Beside searches issued back to back, the seat starves the other reads.** The seat's wait polls `try_lock` every 20 ms (`RS:378-427`), and a thread that releases the seat and takes it again within microseconds is almost never caught between. So the unpinned reads wait out their 250 ms and run on the session's connection: most of them here (449 of 600 at 4 KB), and with a scan parked the first one waited the whole park (3.5 s). A pinned continuation, which waits with no bound, waited up to 7.3 s and 11.4 s. This is the seat's own behaviour, not search's: it needs only two threads and back-to-back reads (found item 12, Call 11).
- **Probe e, the same with no read CB-45d moves** (`E\probe-e.txt`): one thread issues `tag_tree_page` back to back (3,673 pages, 6.7 ms each), another issues 100 `list_dir_children_page`. **100 of 100 directory pages waited 250 ms and were served by the session's connection** (`SeatBusy`), where the same page alone takes 0.3 ms. Both reads are CB-45c's and `read_seat.rs` is unchanged by the trial, so main does the same today (the probe ran on the trial's binary).

## Every consumer, classified (the design §6's last row)

By reading at dada884f; the kind (i) runs are 0g.

**Windows.**

| Read | Consumer | Thread | What it keeps or acts on | Kind |
|---|---|---|---|---|
| `FilterFiles` | `RunFilterQuery`, `W/FilesSidebarViewModel.Filter.cs:672-706`, the one call at `:685`. A typed filter (`:69-115`), a tag chosen in the Tags tree or the editor (`ApplyTagActivation`, `:135-172`), and the automatic re-run after a tree publication (`TreeOperations.cs:741`) | a worker (`Task.Run`, `W/FilesSidebarViewModel.cs:569`); 200 ms debounce; each run awaits the one before (`:409`); a stale answer is dropped by four checks (`:447-450`) | Rows in `FilterResults`. One page of 500 (`:490`); by reading the loop never asks for a second page, since a next cursor exists only when the first page is full (`:689-693`, `S:13161-13167`) | display |
| the filter's rows | Selection opens the note (`SaySelectionAndOpen`, `W/FilesSidebarViewModel.cs:863-887`); Enter opens it (`OpenNode`, `:2519-2530`); Copy path, Reveal, Pin, Add shortcut, Rename, Delete, Duplicate act on `SelectedNode` by its exact path | UI | An exact path. A path that is gone: the selection's open is quiet and the tab reads "missing from disk" after the re-sync (AR-85's outcome, the tree's own open path); Enter speaks "Could not reopen <name>: <detail>" (#2115's sentence); Rename and Delete fail with their own sentences; Pin and Add shortcut store the path | (i) |
| the filter's rows | Copy wikilink (`W/FilesSidebarViewModel.cs:2346-2384`) | UI | The link is formed by `wikilink_for_path`, which stays on the session's connection (CB-45c's 0d; `S:7181-7209`); the row supplies only the exact path | (i) |
| `FullTextSearch` | `VaultSearchSource.Search`, `W/Search/VaultSearchSource.cs:76`; its one caller is `SearchOverlayViewModel.SearchAsync` (`W/Search/SearchOverlayViewModel.cs:810-840`). A typed search, a recent, the reading view's tag (`OpenTagScoped`, `:494-512`) | a worker (`Task.Run`, `:821`); 150 ms debounce; the previous search's token is cancelled when the next starts (`:783`); a stale answer is dropped by five checks (`:856-898`) | Rows in `Rows`, and the count spoken once | display, not re-synced |
| a search row | Enter (`ActivateRow`, `:563-627`; the shell's `Search_OpenRequested`, `W/VaultLifecycleViewModel.cs:2516-2568`) | UI | An exact path, and the row's snippet: the open is asked with `row.StrippedSnippet` (`SearchOverlayViewModel.cs:609-610`) and the shell speaks it, "Opened <name>, line N: <snippet>" (`W/VaultLifecycleViewModel.cs:2564-2567`; `crates/slate-core/src/a11y.rs:2354-2359`). The line is derived from the opened note's text as it is now (`:2580-2600`); the snippet is the index's. So for a note the scan rewrote, a row read before the scan speaks text the note may no longer have, with the line of the new text (line 1 when the term is gone). A path that is gone: "Could not reopen <name>: <detail>", and no "Opened …" sentence | (i), with a spoken answer of the index |
| a search | Recents (`W/Search/SearchRecentsStore.cs:176`) | UI | The query text only. No answer of the read is saved | none |

No Windows consumer is of kind (ii). No production call of either read runs on the UI thread (the #2039 class): both view models capture the dispatcher's context in the app, and their inline arms (`Filter.cs:272-301`, `SearchOverlayViewModel.cs:691-695, 790-805`) are for tests.

**Mac** (by reading; no Mac here).

| Read | Consumer | Thread | What it keeps or acts on | Kind |
|---|---|---|---|---|
| `filterFiles`, `untaggedFiles` | The sidebar filter: `bindSidebarFilterModel` (`M/AppState.swift:7553-7608`) into `SidebarFilterModel` (`M/Sidebar/SidebarFilterModel.swift`): `runQuery` (`:359-360`), the tag scope (`:247-248`), the Untagged scope (`:297-298`), Load More (`:325-333`), the re-run after a Slate-owned structural change (`:446-461`), a day rollover (`:471`) | **the main actor, synchronously** (`:72-73`); 200 ms debounce; nothing can cancel a call in flight | Rows, replaced wholesale; core's `audio_summary` posted, de-duplicated on (query, total) (`:367-372`) | display, not re-synced |
| `filterFiles`, `untaggedFiles` | The dual-pane list pane: `SidebarListPaneModel.Dependencies` (`M/AppState.swift:10805-10840`), `drainPages` (`M/Sidebar/SidebarListPane.swift:226-255`), which walks pages in a loop | a detached task; one `CancelToken` per drain, passed to `listDirFilesPage` only (`:239`); a stale drain is dropped by its generation (`:152-153`) | Rows; it speaks nothing | display, not re-synced |
| filter and list rows | Open, Copy Path, Reveal, Rename, Move To, Delete, Duplicate, Pin, Add Shortcut, Add and Remove Tag, drag (`M/SlateCommands.swift:22-64, 105-115`; the selection snapshot, `M/AppState.swift:7046-7110`) | main actor | Exact paths. Each dispatch checks every item on disk and refuses a gone path with "The sidebar selection changed. Select the items again and retry." (`M/AppState.swift:1858-1859, 1890-1930`). Copy Wikilink forms its link on the session's connection | (i) |
| `fullTextSearch` | `runSearch` (`M/AppState.swift:9807-9914`); the reading view's tag (`M/Reading/ReadingLinkRouter.swift:261-276`) | a detached task with a `CancelToken` (`:9835-9849`); 150 ms debounce | Rows and the count; activation opens by exact path and speaks the row's snippet (`:10422-10517`, the snippet at `:10508-10512`) where the editor cannot take the keys; where it takes them no "Opened" sentence is posted (`postNavigationOutcome`, `:8813-8824`, #1378; corrected at delivery, Codex round 2); recents keep the query text only | display, not re-synced; (i), with a spoken answer of the index |

No Mac consumer is of kind (ii).

**Four of these displays are not re-synced, and the design §6 assumed they were.** The design's last row says "A display is replaced by the rescan's re-sync". That holds for the Windows filter (the tree's publication re-runs it). It does not hold for Windows search (R-9 has no search surface, `W/VaultLifecycleViewModel.ChangeFeed.cs:15-23`), nor for the Mac's filter, list pane and search: the Mac re-runs the filter and the list only on a Slate-owned change (`sidebarMutationToken`) and a container change, and a rescan posts neither (`M/AppState+Rescan.swift:637-735, 1268-1308`). For those four, what replaces the design's premise is the owner's answer to part 2 and to the Mac sentence of the question below (Call 9).

**Core and the CLI.** `slate search` opens the vault, scans, then searches, in one process (`crates/slate-cli/src/commands/search.rs:56-109`), so its search opens the read connection after its own scan committed; `slate list` and `slate open` already open it through `list_files`. Bases' full-text filter calls the free function `search_db::full_text_search` with the connection `base_execute` holds (`crates/slate-core/src/bases/engine.rs:302-320`) and does not move (the design §6). The benches (`scan_bench.rs:320-345, 696, 709`) call the session methods and will time the read connection.

## The design

### 1. The three reads, each through the read seat

- **`full_text_search(query, scope, cancel)`** becomes `self.read_indexed(cancel, |conn| search_db::full_text_search(conn, query, scope, cancel))`. The seat registers the progress handler on whichever connection runs it (`RS:266-290`, `RS:595-607`), so the token is polled inside the statement as well as between rows; the seat's wait and the fallback's wait for the session's connection are cancellable in 20 ms slices (`RS:378-427`; `lock_main_cancellable`, `RS:698-715`). So a superseded search stops waiting at once, where today it waits out the scan and then answers `Cancelled`.
- **The answers of a search that read nothing stay inside the read** (Call 6): the reserved `File` scope's `Unsupported` (`SD:132-136`), an empty query outside a tag scope (`SD:148-153`) and a tag that normalizes to nothing (`SD:281-286`). Today they are answered under the lock, so they wait for a scan. Through the seat they wait only when another read holds the seat past 250 ms during a scan. No production caller sends one during a scan: both hosts answer an empty query themselves (`SearchOverlayViewModel.cs:764-773`; `M/AppState.swift:9819-9826`), no host sends the `File` scope, and the CLI scans before it searches. So `search_db.rs` is not edited.
- The doc comment of `full_text_search` (`S:10684-10689`) says the token is checked between rows; it is rewritten to say the token is also polled inside the statement and during both waits.
- **`filter_files(...)`**: the parse, the date-window validation and the plan stay outside the read, as today (`S:7235-7243`), so an invalid query answers `InvalidQuery` without taking the seat. Then `self.read_indexed(&CancelToken::new(), |conn| sidebar_filter_impl(conn, &plan, scope_dir, scope_tag, paging.clone()))`. `sidebar_filter_impl` takes the plan by reference and clones its bound parameters, because `read_indexed`'s closure is `Fn`: it can run once on each connection (`RS:319-321`), and `SidebarFilterPlan` is not `Clone` (`crates/slate-core/src/sidebar_filter.rs:309-314`).
- **`untagged_files(paging)`**: the same, with `untagged_plan()`.
- The two filter reads take no token, so they run under one that is never cancelled, as CB-45c's five tokenless reads do (`S:7173`, `:7266`, `:7302`, `:7335`, `:9635`). Their wait is for the seat, which another read holds for milliseconds, and after 250 ms for the session's connection.
- **Each may run again on the session's connection** (the design §3: stated per read). None has a side effect. Each is one statement (`S:13078-13126`; `SD:160-197`, `:300-311`, `:355-360`), so on the session's connection it reads one state in autocommit, as it does today.

### 2. No pin and no bound cursor

`full_text_search` has no cursor. The filter's cursor is a key and a path (`S:13019-13044`), read back as "after this key" (`S:13119-13121`); it names no snapshot today, on either connection. It stays unbound, as `list_files`' did under CB-45c's Call I: a continuation is honoured by whichever connection serves it. What that leaves is in Call 5.

### 3. What counts as a failure on the seat, for these reads

The seat's classifier is unchanged (`RS:455-492`). What it means here:

- A query FTS5 refuses is mapped to `InvalidQuery` inside the read (`map_fts5_error`, `SD:435-454`), so it is the read's own answer: the read connection is kept and nothing runs again (the design §3 names this case).
- A damaged full-text index answers a SQLite error that `map_fts5_error` does not map (it maps `ErrorCode::Unknown` only, `SD:435-454`): the read connection is retired, the search runs again on the session's connection and returns that connection's answer, as today. What is new: each search of a damaged index retires the shared read connection, so for the next second (`REOPEN_SPACING`) Quick Open, the tree and the filter are served by the session's connection, which during a scan is the scan's wait, and one warning is logged per search. On main a search never touches the read connection. This spec accepts that (Call 10): a damaged cache is already an error state whose remedy is the rebuild, and the seat's rule (a SQLite failure retires the connection) stays one rule for every read. The two facts that damage the cache (`ST/search.rs:146-217`) are run on the trial with the read log taken (0b), and fact 11 pins it.
- On the seat a read whose token is cancelled answers `Cancelled` even when its last row was already read (`with_sqlite_cancellation`, `crates/slate-core/src/session/directory_page.rs:356-362`). Both hosts drop a cancelled search's answer by token identity, so no reader sees the difference.

### 4. The statement-class helper

Already counts the read connection (the drift table). The search flow's three named members (folder scope, tag with a query, tag with none) must still be reached once they run on the read connection; 0b shows it, and the mutation that removes the helper's hook on the read connection turns the flow red. The filter flow gains a call of `untagged_files`.

### 5. On Windows and the Mac

- **Windows product code: none** under the recommended answers. The filter and the search already run on workers. What changes is when their answers land.
- **Mac product code: none.** The main-actor filter stops freezing the window behind a scan on a cache in WAL. It still waits, with the window frozen, when the read falls back: a vault whose cache is not in WAL, a failed read connection, or the seat held past 250 ms by another read. That is the Mac's #2039, and it goes on #1954.
- CB-45c's W8 is rewritten for the new truth (Facts, W5).

### 6. What does not change

No FFI signature (Call 3). No second read connection (Call 4). `db.rs`, `read_seat.rs`, `directory_page.rs`, the connection census, the connections fact, the cursor formats and the close order are untouched. Bases' full-text filter, `wikilink_for_path` and the task reads stay on the session's connection.

## What a reader meets (the design §5), by reading

Core's sentences: `FileListCount` is "File list, N items", with ". Filtered by tag T." under a tag scope (`crates/slate-core/src/a11y.rs:2625-2631`); the filter's status line is "No results.", "1 result.", "N results.", "N results for #tag." (`sidebar_filter.rs:485-507`); `SearchResultsSummary` is "Search returned no results.", "Search returned 1 result.", "Search returned N results." (`a11y.rs:2347-2351`); a Refresh says "Files refreshed. No changes." or "Files refreshed. N new or changed, R removed." (`a11y.rs:2320-2328`).

**The Windows sidebar filter** (typed, or a tag chosen in the Tags tree or the editor).

- Base: "Filtering files…" shows, the worker waits for the scan, and one count is spoken, the scan's.
- Head: the count from before the scan is spoken at once and the rows show. When the scan's changes publish the tree, the tree's publication re-runs the filter (`TreeOperations.cs:741`) and the re-run speaks the corrected count if the total changed; if it did not, the rows can still change (a rename that still matches) and nothing is said. A Refresh's own sentence does not silence the re-run: only a status held by a Slate-owned change does (`Filter.cs:717-725`).
- The same two counts already follow a filter applied just before a rescan. The etiquette fact (`T/SidebarAnnouncementEtiquetteTests.cs:20-94`) pins the re-run's count after the sidebar's own `Refresh()`, which is the same publication path; no fact pins it after a rescan, and W2 below does.
- A scan that changes nothing publishes no tree and no re-run.
- Keys and selection across the re-run are CB-40's: a result that still matches keeps its row and the keys; one that does not hands the selection to the note's tree row or lets it go, silently, and stranded keys land on the selected row, the first row or the empty notice (`Filter.cs:539-670`; `W/MainWindow.ShellRegions.cs:1404-1408`).
- A row for a note the scan removed or renamed: moving onto it speaks "Selected: <name>" and opens a tab named after the note, quietly; after the re-sync the tab says the note is missing from disk. That is AR-85's outcome, by the same open path. Enter on it speaks "Could not reopen <name>: <detail>" (#2115).
- **During one of Slate's own changes** (the design §5's flows; the owner's Call 10 for Quick Open). A change made from the Files pane (a delete to the Trash, a rename, a new note, an import, a restore) ends by writing its status and holding it for the tree's publication (`HoldStatusForPendingPublication`, `W/FilesSidebarViewModel.FileManagement.cs:150-154`; its callers are `FilesSidebarViewModel.cs:1809, 2152, 2185, 3023, 3122, 3133`, `FileManagement.cs:263`, `Import.cs:344`, `WriteJournal.cs:374`). The publication's automatic re-run then reasserts that status and speaks no count (`Filter.cs:717-725`, W7-7's etiquette: no count after a change's own sentence). Base: a filter typed while such a change holds the session waits for it and speaks the count after it. Head: it speaks the count from before the change at once; the change's sentence follows; the re-run replaces the rows silently, so the corrected count is not spoken. That is not what the owner accepted for Quick Open (two counts). It is what already follows a filter applied just before such a change. For a change that holds no status (a save from the editor), by reading, the re-run speaks the corrected count when the total changed. Which changes can meet a typed filter at all is 0h.

**The Windows search overlay.** It is a modal surface (`W/ModalSurfaces.cs:40-52`): with it open no Refresh can be started, no foreground run starts and a watcher run's sentence is dropped. It can be opened while a scan runs: `DecideSearchOpen` (`W/ModalSurfaces.cs:348-362`) consults the open surfaces and never a scan.

- Base: "Searching" until the scan ends, then the scan's rows and count.
- Head: the rows and the count from before the scan, at once. Nothing re-runs an open search, so they stay until the reader edits the query or closes and reopens the overlay (a reopen runs the kept query again and speaks its count, `:310-343`). A note the scan adds is not listed; Enter on a row whose note the scan removed or renamed closes the overlay and speaks "Could not reopen <name>: <detail>".
- Enter on a row whose note was rewritten outside Slate opens the note and speaks "Opened <name>, line N: <snippet>" with the snippet the index held before the scan: text the note may no longer have, at the line the term has in the new text, or line 1 when the term is gone. On main a search typed during the scan waits and its snippet is the scan's.
- The same holds during one of Slate's own changes: a search typed while it runs lists the state before it, and nothing corrects it.
- The same staleness, the snippet included, already holds for a search whose rows are showing when a rescan lands, and for a note changed outside Slate that no scan has read yet.

**The Mac.** The sidebar filter no longer freezes the window during a scan; it shows and speaks the rows and count from before the scan. Nothing on the Mac re-runs the filter, the list pane or an open search after a rescan (`M/AppState+Rescan.swift:637-735, 1268-1308` touch none of them), so, unlike Windows, no corrected count follows; the rows stay until the next keystroke, Return, a Slate-owned change, or Load More, which appends a page read after the scan to rows read before it. The dual-pane list (silent) answers at once with rows from before the scan for a tag, Untagged and include-subfolders, and keeps them until another container is chosen. Search is as on Windows. What VoiceOver says is not known.

## The owner's question

**What should a screen-reader user hear from the sidebar filter and from search while Slate rescans the vault?**

Today, while a rescan runs, a filter typed in the Files pane, a tag chosen in the Tags tree and a search each wait for the scan: the pane shows "Filtering files…" or the search shows "Searching", and NVDA says nothing until the scan ends (half a second to several seconds on a large vault). On the Mac, typing in the filter during a scan freezes the whole window.

After this change they answer at once, from the vault as it was before the scan.

**Part 1, the sidebar filter.** The count from before the scan is spoken at once ("File list, 12 items"). When the scan finishes and it changed how many files match, Windows speaks the new count ("File list, 13 items"): two counts where one was spoken. If the number did not change, nothing more is said, though rows can change. Moving onto a row whose note the scan removed opens a tab that later reads "missing from disk", as in the Files tree (AR-85).

- **(a) Accept, record it (Recommended).** An AR row in contract 40. The correction is spoken, which Quick Open's is not (AR-84), and the same two counts already follow a filter applied just before a rescan. Cost: nothing built on Windows.
- **(b) Stay silent after the scan.** The automatic re-run after a rescan replaces the rows without a count, as Quick Open's re-rank does. Cost: the reader keeps a wrong count unspoken; a change in `FilesSidebarViewModel.Filter.cs` and `TreeOperations.cs` (files CB-18 may also edit), a change to the pinned etiquette (W7-7 R-3, `SidebarAnnouncementEtiquetteTests`), facts and an NVDA pass.
- **(c) Hold the count until the scan ends.** The rows show at once and the count waits. Cost: a "scan running" signal in the filter's view model, the same shared files, facts and an NVDA pass; a screen-reader user keeps today's wait while a sighted user does not.
- **(d) Keep the filter waiting** (do not move it). Cost: #1718's goal for the filter, and the Mac's frozen window stays.

**Part 2, search.** The results and the count from before the scan are spoken at once ("Search returned 4 results."). Nothing corrects them when the scan finishes: a note the scan added is not listed, and choosing a result whose note the scan removed says "Could not reopen <name>: …". Choosing a result whose note was changed outside Slate opens it and speaks "Opened <name>, line N:" followed by the old text of that line's match, which the note may no longer have. They are corrected when the reader edits the query or reopens search. A search left open across a rescan is already stale in the same way today.

- **(a) Accept, record it, and file the re-run (Recommended).** The AR row records it, and an issue is filed for "an open search is run again after a rescan" on both hosts, since that gap is on main today and is wider than this chunk. Cost: nothing built here.
- **(b) Run an open search again after a rescan, in this chunk, on Windows.** Search joins R-9's re-sync: the rows are replaced, the reader's selected result is kept when it survived, and the new count is spoken when it differs. Cost: a new re-run in `Search/SearchOverlayViewModel.cs`, a hook in `VaultLifecycleViewModel.ChangeFeed.cs` and `Rescan.cs`, an addendum to R-9's family in contract 40, six or more facts, a full NVDA pass of search, and the Mac's twin on #1954 with a VoiceOver pass. It makes the chunk M to L and a second PR is likely.
- **(c) Keep search waiting** (do not move it). Cost: #1718 stays open for search.

**Part 3, a filter typed while Slate itself is changing files** (for example a delete to the Trash or an import, for as long as it runs). Today the filter waits for the change and speaks the count after it. After this change it speaks the count from before the change at once. When the change finishes, its own sentence is spoken (the delete's result), the rows are replaced, and the corrected count is not spoken: Slate does not speak a count after a change's own sentence (W7-7). A filter applied just before such a change already behaves so. For Quick Open the owner accepted two counts in this window (CB-45's Call 10); here the second count is the one the etiquette silences. Which changes can meet a typed filter is measured before the build (step 0h); for Quick Open they were the trash of a file or folder and a batch trash.

- **(a) Accept, record it (Recommended).** The reader started the change and hears its result; the rows are right. Cost: nothing built.
- **(b) Speak the corrected count after the change's sentence**, when a count spoken during the change was wrong. Cost: `FilesSidebarViewModel.Filter.cs` and `FileManagement.cs` (files CB-18 may also edit), a change to W7-7's pinned etiquette, facts and an NVDA pass.

**On the Mac**, under (a) for each part: the filter stops freezing the window, and speaks the count from before the scan with no correction afterwards, because the Mac never re-runs its filter after a rescan (true today for a filter applied before a rescan). The Mac's re-run is recorded on #1954. No VoiceOver pass can be made here.

The AR row under (a) for each part, drafted (the next free number when it lands; AR-85 is the last on main):

> **AR-nn (plan 47 CB-45d, #1718; the owner's answers of 2026-12-19 to the three parts of CB-45d's question, "Accept two counts (Recommended)", "Accept, file re-run (Recommended)" and "Accept (Recommended)"):** during a rescan, the sidebar filter (a typed filter, a tag chosen in the Tags tree or the editor) and vault search on Windows, and the sidebar filter, the Untagged list, the dual-pane list and search on the Mac, answer through core's read connection from the index as of the last commit (CB-45's design, `docs/plans/47_windows_core_closeout/specs/cb45_reads_do_not_wait_behind_a_scan.md`); until the scan commits, that is the vault as it stood before the scan. The Windows filter speaks that count at once and, when the scan's changes publish the tree, its automatic re-run replaces the rows and speaks the corrected count if the total changed, two counts where one was spoken; the same already followed a filter applied just before a rescan. Search, in every scope, speaks its count at once and keeps its rows and that count until the reader edits the query or reopens it, as a search left open across a rescan already did; a row whose note the scan removed or renamed fails to open and says so, and a row whose note the scan rewrote opens it and speaks the snippet the index held before the scan. A filter row for such a note opens as a Files tree row does (AR-85). During one of Slate's own changes that a typed filter can meet (<the changes step 0h finds>), the filter speaks the count from before the change; the change's own sentence follows and the re-run's corrected count is not spoken (W7-7's etiquette), as for a filter applied just before the change; a search typed then lists the state before the change. On the Mac the filter no longer freezes the window during a scan, and its rows and count stay as they were before the scan until it is run again; a Load More after the scan appends rows read after it. AR-85's sentence that a chosen tag's list still waits for the scan ends here. When another read holds the read connection past its 250 ms bound, or the vault's cache is not in WAL, these reads wait for the scan as before. Search and the filter share the one read connection with Quick Open, the tree and the tag tree (the plan lead's ruling of 2026-12-20 on CB-45d's Call 4), so a read that meets a search in flight waits for it. Measured at 10,000 notes: a search for a word every note has holds the connection for 27 ms over notes of 200 bytes and 126 ms over notes of 4 KB, and for three such words 200 ms (worst 244 ms); beside one such search every 150 ms a directory page or a tag tree page waited at most 165 to 191 ms and none fell back. On a vault where one search runs past 250 ms, a read that arrives during it waits 250 ms and then runs on the session's connection, which during a scan is the scan's wait; a page continuation pinned to the read connection waits out the whole search. How the seat passes between threads is #2186.

One row records both surfaces, as AR-85 recorded several; the design asks for a row "for each one accepted" (Call 9). The row as it landed is AR-86 in contract 40. It differs from this draft where delivery learned more: the changes 0h found, #2189 and #2190, and the search-result sentence scoped by host (Codex round 2).

## Facts (each seen red first)

Core, in a new `ST/search_read_connection.rs`, on CB-45c's helpers (`tree_vault`, `change_outside`, `read_behind_a_park`, `assert_answered_behind_the_park`, made `pub(super)` in `ST/tree_read_connection.rs`):

1. `full_text_search_answers_while_a_scan_holds_the_writer`, `filter_files_answers_while_a_scan_holds_the_writer`, `untagged_files_answers_while_a_scan_holds_the_writer`: the scan parked at `"file"`; each answers inside the deadline, served by the read connection, with the rows from before the scan, and with the scan's rows once it committed. The search probes cover the vault scope, a folder scope, a tag with a query and a tag with none. Red on main: the deadline passes.
2. `the_search_and_filter_reads_after_a_scans_commit_see_its_result_while_it_holds_the_writer`: the same reads with the scan parked at `"maintenance"`. Red on main the same way.
3. `the_moved_reads_answer_the_same_from_either_connection`: each read on the read connection and again with it disabled (`disable_read_connection_for_tests`): equal rows, order, totals, summaries, snippets and scores, and an equal second page from the first page's cursor on the other connection; the disabled runs log `ServedByMain`. It pins an equality that holds on main by construction and is green there. Its partner is red first: `a_filter_read_that_runs_twice_answers_as_one_run`: the seat's hook fails the read connection at `Point::End`, after the closure's run (`RS:306`), so the same call runs the closure again on the session's connection; the page equals the clean one, for `filter_files` and `untagged_files`. Seen red by the mutation that drains the plan's parameters on the first run (a take where the clone belongs): the second run binds none.
4. `a_search_the_index_refuses_keeps_the_read_connection`: the session's connection held, a query FTS5 refuses answers `InvalidQuery` with core's sentence inside the deadline; no `Retired` event; the next read is served by the same open. Red on main: the deadline passes. Mutation: the refusal mapped after the seat's classifier.
5. `a_search_cancelled_while_it_waits_is_cancelled`: with the read connection disabled and the session's connection held, a search whose token is then cancelled returns `Cancelled` inside a bound; and the same with the seat held. Red on main: it waits for the mutex.
6. (Withdrawn with Call 6: the answers that read nothing stay inside the read.)
7. `an_invalid_filter_never_takes_the_seat`: the same hold; an unparsable filter answers `InvalidQuery`. Green on main, where the parse is before the lock too; seen red by the mutation that moves the parse into the closure.
8. `a_search_cancelled_inside_its_statement_leaves_the_read_connection_idle`: the progress handler at every step (`progress_interval_test_hook`), the token cancelled from the hook; `Cancelled`; then no statement of the read connection is busy (`sqlite3_stmt_busy` over its statements) and a TRUNCATE checkpoint from the session's connection is not busy. For the filter, which takes no token, the same two checks after a page is read. It guards the closure's own statements (CB-45b's fact 4 guards the seat). "In autocommit" is not asserted: a COMMIT succeeds over a statement still stepping (the red team's run), so it could not turn red. Seen red by `std::mem::forget` on the closure's `Rows` (a cursor cannot leave the closure by a borrow).
9. `a_filter_walk_begun_during_a_scan_reads_both_sides_of_its_commit` (under Call 5 (a)): pages of 2; page 1 is read on the read connection while the scan is parked at `"file"`, page 2 after its commit. Three outside changes, each with its one expected outcome: a rename to a name sorting later (the note is listed under both names), a rename to a name sorting earlier (under neither), and a title change that moves the sort key without changing the path (`S:13119-13121` keys on `slate_effective_name_key`; the same path is listed twice or not at all). Page 2's `total` and `audio_summary` are the commit's, beside page 1's rows. Red on main by its deadline (page 1 waits for the scan). It would be rewritten if Call 5 bound the cursor.
10. The statement-class fact stays green with the filter flow driving `untagged_files`; seen red by removing the helper's hook on the read connection.
11. `a_search_of_a_damaged_index_retires_the_read_connection_and_answers_from_the_sessions` (Call 10): the damage of `ST/search.rs:150-172`; the search answers that fact's `Db` error; the log holds `Retired` and `ServedByMain`; the next read after the spacing opens the read connection again. Red on main, where no read connection is touched (no `Retired`).

Existing core facts that must stay green unchanged: `ST/search.rs` (the refusal facts `:48-144`, `:223-261`, the damaged-cache facts `:146-217`, the cancelled-token fact `:522-534`), `crates/slate-core/tests/sidebar_filter_exec.rs`, `ST/final_sigma.rs`, `ST/scan.rs:2560`.

Windows, on CB-45c's `Rig` and `HeldScan`:

- W1 `AFilterTypedDuringARescanAnswersWhileTheScanHoldsTheWriter` (`T/FilesSidebarReadConnectionTests.cs`): a filter typed under the hold; its rows and `FileListCount` with the count from before the scan arrive inside `Deadline` with the scan still held. Red on main: the deadline passes.
- W2 `AFilterTypedDuringARescanSpeaksTheCorrectedCountWhenTheScanChangedIt`: after the release and the re-sync, a second `FileListCount` with the scan's total, and the rows are the scan's. Red on main: one count. Its twin `…SaysNothingMoreWhenTheTotalHolds`: a scan that renames a matching note and changes no total speaks no second count. Red on main: the first count is missing during the hold.
- W3 `ASearchRunDuringARescanAnswersWhileTheScanHoldsTheWriter` (a new `T/SearchOverlayReadConnectionTests.cs`): a `SearchOverlayViewModel` over a `VaultSearchSource` on the real session; rows and `SearchResultsSummary` with the count from before the scan inside `Deadline`, the scan still held. Red on main: the deadline passes.
- W4 `ASearchRunDuringARescanKeepsItsRowsAndItsCountAfterTheScan` (under the owner's (a) for search): after the release and the re-sync the rows and the summary are unchanged and nothing more is announced; reopening the overlay speaks the scan's count. Red on main: no count during the hold. Under (b) it is replaced by the re-run's facts.
- W5 CB-45c's W8, `ATagReachedDuringARescanKeepsTheFilterThroughTheTagReload` (`T/FilesRegionLandingTests.ReadConnection.cs:94-160`), rewritten: the tag's list and its count arrive while the scan is held (asserted before the announcements are cleared at `:137`), and after the re-sync the re-run's count is announced once when the tag's total changed (`gonetag`: 1 to 0; `keeptag`: 1 to 2), with the keys and the tag selection as W8 asserts today. `Resync` (`:165-175`) waits for the refresh and drains the dispatcher but not for the re-run's worker, so the rewrite pumps until the re-run's `FilterCompletion` before it asserts. Red on main: the list does not arrive under the hold.
- W6 `ATagChosenInTheEditorDuringARescanListsItsFilesWhileTheScanHoldsTheWriter`: the editor's tag activation (`ApplyTagActivation`, `Filter.cs:135-172`) under the hold; the scoped list and "File list, N items. Filtered by tag T." inside `Deadline`. Red on main by the deadline.
- W7 `AFilterTypedDuringASlateOwnedChangeSpeaksTheCountFromBeforeIt` (under the owner's (a) for part 3; the change is one 0h finds can meet a typed filter): the session held as the change holds it, a filter typed; the count from before the change is announced inside `Deadline`; after the change its status is reasserted, the rows are the change's, and no second count is announced. Red on main: the count waits for the change. Under (b) it asserts the second count.
- W8 `ASearchResultReadBeforeAScanSpeaksTheIndexsSnippetWhenOpened` (under the owner's (a) for part 2): a note rewritten outside Slate, a search under the hold, Enter on its row after the release; `SearchResultOpened` carries the row's snippet and the line of the new text. Red on main: no row under the hold.

Swift, in `MT/FileTreeReadConnectionTests.swift` on its `HoldingListener` and `answerWhileAScanHoldsTheWriter` (`:38-138`): `testFullTextSearchAnswersWhileAScanHoldsTheWriter` (0 rows for `fresh` before the scan, 6 after), `testFilterFilesAnswersWhileAScanHoldsTheWriter` (20 in `f` before, 25 after) and `testUntaggedFilesAnswersWhileAScanHoldsTheWriter` (its own fixture, `untaggedVault`, a copy of `changedVault` with one untagged note added outside Slate: 0 before, 1 after; `changedVault` itself is not changed, so CB-45c's twins at `:140-185` keep their values). `answerWhileAScanHoldsTheWriter` returns only the answer during the hold (`:101-138`), so each twin reads once more after the scan for its second value. Seen red as CB-45b's fact 14 and CB-45c's twins were: a throwaway draft PR with the three reads routed back to the session's connection, the Mac lane red on these three, the probe deleted.

## Files and overlap with CB-18

**Edited, non-test:** `S` (the three bodies, `sidebar_filter_impl`'s plan parameter, `full_text_search`'s doc comment, the test module line); `docs/plans/40_nvda_matrix_remediation_contracts.md` (one AR row, appended after AR-85); this spec, at `docs/plans/47_windows_core_closeout/specs/cb45d_search_and_the_sidebar_filter_do_not_wait_behind_a_scan.md`.

**Test files:** `ST/search_read_connection.rs` (new); `ST/tree_read_connection.rs` (helpers made `pub(super)`); `ST/statement_class.rs` (the filter flow's `untagged_files` call); `T/FilesSidebarReadConnectionTests.cs` (W1, W2, W6, W7); `T/SearchOverlayReadConnectionTests.cs` (new; W3, W4, W8); `T/FilesRegionLandingTests.ReadConnection.cs` (W5); `MT/FileTreeReadConnectionTests.swift`.

**Not edited:** `crates/slate-uniffi/src/lib.rs` and the generated bindings (its doc comments for the three methods say nothing of the lock and stay); `crates/slate-core/src/search_db.rs`, `db.rs`, `session/read_seat.rs`, `session/directory_page.rs`, `sidebar_filter.rs`; the benches; `docs/help`; every file under `W` and `M`.

**Overlap with CB-18 (#1671, the Files tree's landing after a date group's last note is deleted).** Under the recommended answers CB-45d edits no `FilesSidebarViewModel*.cs` file and no `MainWindow*.cs` file. The shared ground is test files only: `T/FilesRegionLandingTests.ReadConnection.cs` (one fact, W8) and `T/FilesSidebarReadConnectionTests.cs`; if CB-18 adds landing facts to another `FilesRegionLandingTests` partial there is no textual overlap. CB-18 owns `ShellAccessibilityTests*.cs` this wave; CB-45d adds no gate journey. Only the owner's answers (b) or (c) to part 1, or (b) to part 3, would bring `FilesSidebarViewModel.Filter.cs`, `FilesSidebarViewModel.TreeOperations.cs` or `FilesSidebarViewModel.FileManagement.cs` in, and then CB-18 merges first and CB-45d merges main in.

**Registers.** No `A11yEvent` construction site moves (the trigger ledger is unchanged). No command, chord, leaf, setting, help document or CLI verb (the parity matrix is unchanged). No new connection (the connection census and the connections fact are unchanged). `SaveChainAdmissionCensus` lists both calls among the reads and does not change. No focus manifest entry. The plan's `lib.rs` row is not joined.

## Expected NVDA phrases, base and head

On CB-45c's fixture (large notes rewritten outside Slate, so a Refresh's scan runs for seconds), the vault watcher off unless the sequence needs it, Slate on a device-state root of its own. Each recorded on base and on the trial or head. By reading:

| Sequence | Base | Head |
|---|---|---|
| F1. Files: Refresh from the palette; during the scan a filter typed that the scan changes the total of | after the scan: "Files refreshed. N new or changed, R removed." and one "File list, K′ items" (their order is to be recorded) | at once: "File list, K items"; after the scan: "Files refreshed. …" and "File list, K′ items" |
| F2. As F1, the scan leaving the total as it was | after the scan: the Refresh sentence and "File list, K items" | at once: "File list, K items"; after the scan: the Refresh sentence only |
| F3. Refresh; during the scan the keys moved onto a tag in the Tags tree | the tag's list after the scan | the tag's list and its count at once; the corrected count after the scan when it changed |
| F4. As F1, then Down onto a result the scan removes, during the scan; Enter on it | not reachable during the scan | "Selected: <name>" and the row; a tab named after the note; after the re-sync the tab reads "<name>, missing from disk" silently. Enter: "Could not reopen <name>: <detail>" (the detail is to be recorded) |
| S1. Refresh; during the scan the search overlay opened and a query typed | after the scan: "Search returned N′ results." | at once: "Search returned N results."; after the scan the rows and the count stay; whether the Refresh sentence is spoken with the overlay open is to be recorded |
| S2. As S1, then Enter on a result the scan removes | not reachable during the scan | "Could not reopen <name>: <detail>" |
| S3. As S1, then Escape and the overlay opened again after the scan | "Search returned N′ results." | "Search returned N′ results." |
| S4. In the reading view, a tag activated during a scan (search's tag scope with no query) | the tag's files after the scan | the tag's files from before the scan, at once |
| S5. As S1, then Enter on a result whose note was rewritten outside Slate | not reachable during the scan | "Opened <name>, line N: <the old snippet>" |
| F5. Refresh; during the scan a tag activated in the editor | the tag's list and "File list, N items. Filtered by tag T." after the scan | both at once; the corrected count after the scan when it changed |
| F6. One of Slate's own changes that 0h finds can meet a typed filter (expected: a folder sent to the Trash); a filter typed while it runs | after the change: its sentence and one count, the change's (their order is to be recorded) | at once: the count from before the change; then the change's sentence; no second count |

## #1954 and #1955

**#1954 (Mac work owed), one comment:**
- The Mac's sidebar filter calls `filterFiles` and `untaggedFiles` synchronously on the main actor (`M/Sidebar/SidebarFilterModel.swift:72-73, 247-248, 297-298, 325-333, 359-360, 446-461`). CB-45d frees it behind a scan on a cache in WAL; it still freezes the window when the read falls back. Taking the call off the main actor is the Mac's own change.
- The Mac never re-runs its filter, its dual-pane list or an open search after a rescan (`M/AppState+Rescan.swift`); Windows re-runs the filter (`W/FilesSidebarViewModel.TreeOperations.cs:741`). After CB-45d a filter typed during a scan keeps the rows and the count from before it.
- A check on a Mac, with VoiceOver: a filter typed, a tag chosen, the Untagged row, the dual-pane list and a search, each during a rescan; and opening a search result whose note the scan removed. By reading, `M/AppState.swift:10422-10517` may post "Opened <file>, line N: …" after a load that failed; that needs a Mac to settle.
- The Mac speaks a search result's snippet when it opens it (`cleanSnippet`, `M/AppState.swift:10508-10512`), so a result read before the scan speaks the index's old text, as on Windows. Corrected at delivery (Codex round 2): that holds only where the editor cannot take the keys (the reading view, a canvas, a base); where it takes them the Mac posts no "Opened" sentence (`M/AppState.swift:8813-8824`, #1378).
- The Mac's kind (i) consumers, each to be run from a filter row and a list row whose note a scan removed: Open, Copy Path, Reveal, Rename, Move To, Delete, Duplicate, Pin, Add Shortcut, Add and Remove Tag, drag; and a walk of the list pane and a Load More begun during a scan (Call 5), including whether the list shows one path twice.
- `not delivered: VoiceOver pass` goes in the PR.

**#1955 (deferred finds):** none yet. The filter's missing token (the design's found item 4) is a High find by AGENTS.md, since its fix is an FFI change, and is filed if Call 3 is ruled as recommended.

## Found on the way (sized by AGENTS.md)

1. The design's citations for `filter_files`' FFI lines, the automatic re-run and the search summary have moved (the drift table). Small; fixed here, in this spec's citations.
2. The Mac's sidebar filter runs its core calls on the main actor, so a filter typed during a scan freezes the window. Fixed here for a cache in WAL by the move; the rest on #1954.
3. A cancelled search waits out a scan before it answers `Cancelled` (`S:10696`). Small; fixed here by the seat's cancellable waits (fact 5).
4. `full_text_search`'s answers that read nothing are given under the lock (`SD:132-153`, `:281-286`). Not reachable from a host or the CLI during a scan, and through the seat they wait only behind a read past its bound. Not fixed (Call 6); no issue.
5. CB-45c's W8 pins the tag's filter waiting for the scan. Small; rewritten here (W5).
6. No host runs an open search again after a rescan (`W/VaultLifecycleViewModel.ChangeFeed.cs:15-23`; `M/AppState+Rescan.swift`). On main today. High (a design, both hosts, new speech); filed under the owner's answer (a) to part 2, or built under (b).
7. The Mac never re-runs its filter or list pane after a rescan. On main today. On #1954.
8. `filter_files` and `untagged_files` take no cancel token (the design's found item 4). High (an FFI change); filed under Call 3.
9. By reading, the Mac's search activation may announce "Opened …" for a note that failed to load. Not verified; on #1954 as a check.
10. Opening a search result speaks the index's snippet beside a line taken from the note's text as it is now (`W/VaultLifecycleViewModel.cs:2564-2567, 2580-2600`), so for a note changed since it was indexed the two disagree. On main today for a search left open across a rescan; reached sooner on head. A fix (the snippet from the opened text) is new spoken text on both hosts: High. Recorded in the AR row under the owner's (a) to part 2, and named in the issue of item 6.
11. A filter applied before one of Slate's own changes keeps its spoken count after the change, by W7-7's etiquette (`Filter.cs:717-725`). On main today, by design; head reaches it for a filter typed during the change. The owner's part 3.
12. (Filed: #2186.) The read seat does not hand itself over fairly (Call 11). `take_read_seat` polls `try_lock` every 20 ms, so a thread that issues seat reads back to back keeps the seat from a waiting thread: the waiter's unpinned reads fall back after 250 ms, and a pinned continuation waits with no bound. Measured in 0d and, with two reads already on the seat on main, in probe e. On main today. Filed or deferred by Call 11.
13. A read through the seat costs 1 to 10 ms more than on the session's connection (0c), for the reads CB-45b and CB-45c moved as well. Cause not isolated. Inside the filter's budget at the median. Noted; a line on #1955 if the lead wants it tracked.
14. (Filed: #2189.) Reveal, Pin, Add to Shortcuts and Rename on a row whose note is missing from disk confirm, say nothing or give a wrong reason (0g). On main today for any row that outlives its note; reached more often since CB-45c and here. High (new spoken sentences).
15. (Filed: #2190.) A folder rename and a batch move hold the window's thread until they finish: 11 s for a folder of 2,000 notes (0h). On main today. High (a design; the Files sidebar's command, undo and focus code).
16. During an import a typed filter speaks a count of the notes copied so far and no count after the import (0h), on main as on head. It is W7-7's etiquette, which the owner's answer to part 3 keeps; recorded in AR-86. No issue.
17. `read_seat.rs`'s comment on `sqlite_failure` named only Quick Open's statement as fixed (the diff red team's nit). Small; fixed here.

## Calls for the lead

**Owner. The owner's question above, parts 1, 2 and 3.** Recommended: (a), (a) and (a). Cost: nothing built beyond the move; one AR row; one issue filed for the re-run of an open search (which also names the stale snippet).

**Call 1. The order of the owed runs.** The core probes (0a to 0d) need a cargo build, so they wait for space on C:; the Windows holds and NVDA (0e to 0h) wait for the desktop. Recommended: the owner's question goes to the owner now, since no option turns on a number (part 3's list of changes is filled in from 0h before the AR row lands); Calls 2, 3, 5, 6, 7, 8, 9 and 10 are ruled now; **Call 4 is not ruled until 0c and 0d have run**, and no product code is written before 0a to 0d. Cost: the build starts later than the rulings.

**Call 2. Closing #1718.** The PR says `Closes #1718`. What still waits behind a scan afterwards, each with its own issue or reason: the reads the design §6 keeps on the session's connection (the note panels, task reads, Bases, the graph, `wikilink_for_path`); #2039 (`CopyWikilink`, `RefreshExternalStaleness`); #2140 (the links leaf); the fallback cases (no WAL, a failed read connection, the seat past its bound). Recommended: close, with those named in the PR body. Cost: none.

**Call 3. Does `filter_files` gain a cancellation token across the FFI? Recommended: no; file the issue.**
- Why not. On the seat a filter read holds one connection for its own run time and no longer for a scan's: the budget is 50 ms at 10,000 files (0c measures it). A token would stop a superseded run early, but: on the Mac the filter model calls core synchronously on the main actor, so no token it made could ever be cancelled; only the dual-pane list has one to pass. On Windows the run that is wanted holds the seat for the same time with or without a token. And during a fallback the filter waits for the session's connection exactly as it does today.
- Cost of (a) no token: a superseded filter run finishes its read before the next starts, as today.
- Cost of (b) a token: `U:1017` and `:1072`, both bindings regenerated, `W/FilesSidebarViewModel.Filter.cs` (a file CB-18 may edit) to bridge its `CancellationToken`, four closures in `M/AppState.swift` and `SidebarListPane.swift`, test fakes on both hosts, Swift edits made blind, and the plan's seventh FFI chunk. Size M becomes M to L.
- If ruled (a): an issue is filed (labels rust, windows), naming the Mac list pane's drain token as its natural first user.

**Call 4. One read connection; search gets none of its own. Recommended, subject to 0c and 0d: (a). Not to be ruled before them.** The design left this to this phase's measurement, and the measurement is owed.
- What the move costs against main. On main a search runs on the session's connection, so the reads CB-45b and CB-45c moved (Quick Open's rank, the tree and directory pages, the tag tree, `list_files`) never wait for it. On head they share the seat with search and the filter. While one of those holds the seat: another seat read waits up to 250 ms (`RS:28`) and then runs on the session's connection, which outside a scan is free and during a scan is the scan's wait, a wait main does not have for those reads; a continuation pinned to the read connection waits for the seat with no bound (CB-45c's Call J (b)), so for the whole search; and both waits poll in 20 ms slices, so a read can resume up to 20 ms late.
- How long a search holds the seat. The statement has no `LIMIT`: it computes a snippet and a score for every match and sorts them before its first row (`SD:160-197`), and the read connection's cache is 512 pages. So a common word in a large vault is the long hold. 0c measures it; 0d measures what the other reads then pay.
- Who can meet it. On Windows the search overlay is modal, so Quick Open cannot be open with it; what can run beside a search is a tree or tag tree publication (a watcher's re-sync) and the filter's automatic re-run. On the Mac the main-actor filter can wait behind a search for 250 ms and then for the session's connection.
- (a) Accept and record it in the AR row (the sentence is drafted there). Cost: the above, sized by 0c and 0d.
- (b) A second seat for search and the filter: a fourth connection per session (about 2.3 MB and three handles), `db.rs`, `read_seat.rs`, the connections fact, the connection census and the close order all change; M to L, and a shared-file edit the plan's §6 does not list for this chunk.
- (a) stands if a search a reader would type holds the seat for less than its bound at 10,000 notes, or if the reads behind it lose nothing a reader would notice in 0d. Otherwise this call comes back with the numbers.

**Call 4, with the numbers (2026-12-20). Recommended: (a), one read connection, with three things said.** Both tests above are met, the first narrowly.
- A search a reader would type holds the seat for 27 ms (200 B notes) to 126 ms (4 KB notes) for a word every note has, and 200 ms (worst 244 ms) for three such words over 4 KB notes: under the 250 ms bound at 10,000 notes, and past it at about twice that size. The filter holds it for at most 43 ms, the untagged list for 11 ms.
- Beside a typed search (one every 150 ms), no read fell back to the session's connection in 0d, with a scan or without, so no read CB-45b or CB-45c moved met the scan's wait again. What such a read pays is a wait for the one search in flight: worst 165 to 191 ms at 4 KB where main's worst is 1 to 11 ms; medians unchanged.
- What is to be said, in the AR row and the PR: (1) on a vault large enough that one search runs past 250 ms, a read that arrives during it waits 250 ms and then runs on the session's connection, which during a scan is the scan's wait; the AR row's last sentence already says so. (2) A pinned continuation waits out the whole search. (3) The seat does not hand itself over fairly (Call 11); search and the filter add no back-to-back reader on Windows (search is debounced and cancelled, the filter reads one page), and one on the Mac (the list pane's drain of filter pages), where CB-45c's drains already are.
- (b), a second seat, would take search's own hold off the other reads. It does not remove the starvation of Call 11, which two threads on one seat already show, and it costs what is written above. Not recommended on these numbers.

**Call 5. The filter's cursor is not bound to a snapshot. Recommended: (a) say it and pin it, as CB-45c's Call I.** Windows reads one page and is not affected. On the Mac the list pane's drain walks pages, and the filter's Load More reads a later page: a walk the scan's commit lands inside lists a renamed note under neither name or under both, lists a note whose title changed twice under one path or not at all, and Load More after a scan appends rows read after it to rows read before it and takes its total and its spoken summary from the later page (`M/Sidebar/SidebarFilterModel.swift:334-338`). Each can happen on main today when a scan starts between two pages; a walk begun during a scan is new. What the Mac's list does with one path twice is not known (#1954). (a) Fact 9 pins it and the AR row says it. Cost: none. (b) Bind the cursor to its source and snapshot, refusing a stale continuation: a new refusal the Mac's drain and Load More must restart on, made blind; M.

**Call 6. The answers of a search that read nothing are not moved out of the read. Recommended: leave them.** The first draft moved them before the seat (a function in `search_db.rs`). The red team showed no production caller reaches the case during a scan (design 1), and that a tag normalizing to nothing was a third such answer. Leaving them keeps `search_db.rs` unedited. Cost: with a read past the seat's bound during a scan, a search that reads nothing waits for the scan, as every search does today.

**Call 7. Files outside the plan's §6 rows for CB-45d.** Contract 40 (one AR row; the row joins §6's contract 40 line); `T/FilesRegionLandingTests.ReadConnection.cs` (CB-45c's W8, rewritten). Recommended: admit both. Cost: none beyond the edits.

**Call 8. The #1954 comment** as drafted above, and the two issues (found items 6 and 8) under the recommended answers. Recommended: post and file once the Calls are ruled.

**Call 9. Four displays are not re-synced, and one AR row records both surfaces.** The design §6 let a display take the read connection's answer because the rescan's re-sync replaces it. Windows search and the Mac's filter, list pane and search are not re-synced (the consumers section). Recommended: they move on the owner's answer to part 2 and the Mac sentence, which is put to the owner in those words, and not on the design's premise; and one AR row records the filter and search together, as AR-85 recorded several surfaces, where the design's CB-45d row says "an AR row for each one accepted". Cost: none. If the owner refuses part 2, search does not move and #1718 stays open for it.

**Call 10. A search of a damaged full-text index retires the shared read connection. Recommended: accept, pin it (fact 11).** Design 3 says what it costs: for a second after each such search, the other seat reads run on the session's connection. The other choice is to answer FTS corruption as the closure's own answer, so the read connection is kept: a second rule in the classifier's place, in `read_seat.rs` or in `map_fts5_error`, for a state whose remedy is a rebuild. Cost of accepting: none built.

**Call 11 (new, from 0d). The read seat starves a waiting read when another thread issues reads back to back. Recommended: (b), file it, with the numbers; do not change the seat in CB-45d.** `take_read_seat` polls `try_lock` every 20 ms (`RS:378-427`). In 0d, beside back-to-back searches on the trial, 449 of 600 reads gave up after 250 ms and ran on the session's connection (during a parked scan the first waited 3.5 s), and a pinned continuation, which has no bound, waited up to 11.4 s. Probe e shows the same with two reads CB-45c already moved (found item 12), so it is on main today: a level or tag tree drain beside any other seat read. CB-45d adds no back-to-back reader on Windows, and on the Mac adds the list pane's drain of filter pages beside the drains already there.
- (a) Fix it here: a fair hand-over in `take_read_seat` (a queue of waiters, so a release wakes the oldest). It edits `crates/slate-core/src/session/read_seat.rs`, which this chunk otherwise leaves alone and every moved read runs through; it wants facts of its own and its own red team. Medium by the files it touches; I size it High because it is a design in CB-45b's seat.
- (b) File it as its own issue, cited from the AR row's sentence on the 250 ms bound and from the PR. Cost: until it is fixed, back-to-back reads on one thread can push another thread's reads to the session's connection, as on main today.
- (c) A line on #1955 in place of an issue. Same cost as (b).

## Rulings

**The owner's answers**, given on 2026-12-19 through the lead's question, verbatim:

- Part 1 (the sidebar filter during a rescan): "Accept two counts (Recommended)".
- Part 2 (search during a rescan): "Accept, file re-run (Recommended)".
- Part 3 (a filter typed while Slate itself is changing files): "Accept (Recommended)".

So nothing is built on Windows or the Mac beyond the move; one AR row records all three parts; the re-run of an open search is filed.

**The lead's rulings**, 2026-12-19:

| Call | Ruling |
|---|---|
| 1 | Yes, in that order: the owner's question first, the other Calls ruled now, Call 4 after 0c and 0d |
| 2 | The PR says `Closes #1718` |
| 3 | No FFI token. The issue is filed after the owner's answer |
| 4 | Ruled 2026-12-20, on the numbers of "Step 0 results": (a), one read connection. The AR row and the PR say the 250 ms fall-back and the pinned continuation's wait, with the 0c and 0d numbers |
| 5 | As recommended: (a), say it and pin it (fact 9) |
| 6 | As recommended: the answers that read nothing stay inside the read; `search_db.rs` is not edited |
| 7 | As recommended: contract 40 and CB-45c's W8 file are admitted |
| 8 | The #1954 comment is posted and the two issues are filed once the owner's answer is in, so they carry it |
| 9 | As recommended: the four displays move on the owner's answer; one AR row for both surfaces |
| 10 | As recommended: accept, and pin it (fact 11) |
| 11 | Ruled 2026-12-20: (b). Filed as #2186 (bug, rust), on main and sized High, with probe e's numbers; the PR names it in its found count |
| Found item 13 | A #1955 line (`E\line-1955-seat-overhead.md`), posted when the PR is open so that it names the PR, as #1955's rule asks |

The lead's conditions that stand until lifted: the desktop is reserved (the mode is `home-only`), so no Windows held-scan run, no NVDA, no 0e to 0h and no whole unit run; one cargo build at a time. The core half is built now (2026-12-20), failing facts first; the Windows and Swift twins and the NVDA check follow when the desktop is free.

## Verified by running, by reading only, and not verified

**Added 2026-12-20, at delivery.** By running: the twelve core facts red on main's code and green on the change, and their mutations ("What delivery changed"); `cargo fmt --all -- --check` and `cargo clippy --all-targets --workspace --locked -- -D warnings`, clean; the `test-fast` recipe by hand (3,488 passed, 19 skipped, 0 failed; the three guards; doc tests); `cargo bench --workspace --no-run`; the Windows twins red with main's native library and green with head's (19 of 19); 0f, 0g and 0h with NVDA on both builds; the whole of SlateWindows.Tests in Release on ea74f39e (main d1335cb7 merged in), under the desktop lock with no home-runner job in progress, 15:58 to 16:59: 10,391 tests, 10,387 passed, 0 failed, 4 skipped by their own runtime conditions (`E/whole-unit-a.txt`). Those items leave the lists below. Still by reading only: the Swift twins until the Mac lane runs them. Still not verified: everything on a Mac, including what VoiceOver says (`not delivered: VoiceOver pass`, #1954); 0g's commands on base (they are unchanged code); how long a real trash holds the session's connection inside W7 (0h timed the whole change: 0.6 to 0.9 s).

**Added 2026-12-20, by running (the core probes; "Step 0 results"):** the three reads wait for a parked scan on main (59 of 59 recorded runs) and answer during it on the trial through the read connection (60 of 60), with the rows from before the scan at its first file and the scan's rows after its commit; FTS5 runs on `open_reader`'s connection in WAL; the whole `slate-core` lib suite passes on the trial (2,831 passed, 0 failed); a damaged full-text index retires the read connection and answers from the session's; each read's hold time at 10,000 notes; what a paced and a back-to-back search cost the reads already on the seat; the seat's starvation with two reads already on it. Those items leave the "Not verified" list below. Still not verified: everything that needs the desktop (0e to 0h), and everything on a Mac.

- **By running, in this chunk:** nothing by Principal B. Drive C: had no free space and the desktop was reserved (the state note at the top). The red team ran SQLite 3.50.4 through Python, in memory (not WAL, not `open_reader`'s configuration; the repo bundles a newer SQLite): FTS5's `MATCH`, `snippet`, `bm25` and `ORDER BY rank` on a `SQLITE_OPEN_READONLY` connection beside a writer, with no `SQLITE_READONLY`; a refused query answers `SQLITE_ERROR`; an interrupt from the progress handler leaves no statement busy after a reset; a COMMIT succeeds over a statement still stepping.
- **By running, in earlier phases, on code this chunk does not change:** the design's step 0 (search's wait on main; search on a read-only second connection during a parked scan); CB-45c's 0a (every session read waits for a park on main); the read seat's facts on main's CI.
- **By reading only:** everything about the hosts, including every spoken sentence and its order; the consumers table; that the Windows filter reads one page; that the three reads are one statement each and that the filter's parse, validation and plan read no database (the red team read both again and agrees); the statement-class flows; that the existing search facts pass on the seat.
- **Not verified:** every number 0a to 0d owes, and so Call 4; the filter and untagged reads behind a scan at all; FTS5 on `open_reader`'s connection in WAL; which of Slate's own changes can meet a typed filter, and whether each commits once (0h); the order of the Refresh sentence and the filter's count; whether "Filtering files…" is spoken; whether the Refresh sentence is spoken with the search overlay open; the exact "Could not reopen" detail on Windows; anything on a Mac, including what its list does with one path twice; what VoiceOver says.

## Red team record

One fresh Opus xhigh pass on 2026-12-19 (agent a66f89f46ba3f05e4), reading origin/main at dada884f, with small in-memory SQLite runs and no files written. Its verdict: the core move is sound by reading and by experiment; the first draft was not ready for the owner. 0 blockers, 4 major, 9 minor, 3 nits. Each finding and what this spec did with it:

| # | Severity | Finding | Folded in as |
|---|---|---|---|
| 1 | Major | A filter typed during one of Slate's own changes speaks the count from before it, and the change's held status silences the corrected count; not what the owner accepted for Quick Open (Call 10) | "What a reader meets", the owner's part 3 with its options, the AR row, W7, sequence F6, run 0h, found item 11. Principal B read `Filter.cs:708-743` and `FileManagement.cs:140-154` again and agrees |
| 2 | Major | Opening a search result speaks the index's snippet, so a row read before the scan speaks old text | The consumers table, "What a reader meets", the owner's part 2, the AR row, W8, sequence S5, #1954, found item 10. Read again at `SearchOverlayViewModel.cs:609-610` and `VaultLifecycleViewModel.cs:2564-2567`: agreed |
| 3 | Major | "No read is ever slower than on main" is false: CB-45b's and CB-45c's reads now share the seat with search, whose statement has no `LIMIT`; Call 1 ruled Call 4 too early | The sentence is struck. Call 4 states the cost against main and is not ruled before 0c and 0d; 0d measures the other reads' latency; "In brief" and the AR row say it |
| 4 | Major | Four surfaces were called "display", but the design's display is one the re-sync replaces | Relabelled "display, not re-synced"; the paragraph after the consumers tables; Call 9 |
| 5 | Minor | A damaged full-text index retires the shared read connection on every search | Design 3, run 0b, fact 11, Call 10 |
| 6 | Minor | Fact 9 tested main's tear, not the new one; the same-path case and the total were missing | Fact 9 rewritten (the walk begun during a parked scan, three changes each with one outcome, the total); Call 5 |
| 7 | Minor | The kind (i) runs were open and Enter only; none on the Mac | 0g lists each command; the Mac's on #1954 and `not delivered` |
| 8 | Minor | Call 6's benefit is not reachable, and it missed the empty tag | Call 6 reversed: the answers stay inside the read; `search_db.rs` is not edited; fact 6 withdrawn; found item 4 |
| 9 | Minor | The Swift twins need a second read and a fixture that does not shift CB-45c's values | The Swift paragraph: `untaggedVault`, and a read after the scan |
| 10 | Minor | W5's rewrite could race the re-run's worker | W5 pumps to the re-run's `FilterCompletion` and asserts the first count before the clear |
| 11 | Minor | Fact 8's mutation cannot be built and its autocommit check cannot turn red | Fact 8: the busy-statement check and the checkpoint carry it; the mutation is `std::mem::forget` on the `Rows` |
| 12 | Minor | No fact or sequence for the editor's tag, nor for findings 1, 2 and 5 | W6, W7, W8, fact 11, sequences F5, F6, S5 |
| 13 | Minor | Five wrong citations; the etiquette fact pins the count after `Refresh()`, not after a rescan | Each corrected in place; the etiquette sentence reworded, and W2 pins the rescan |
| 14 | Nit | `full_text_search`'s doc comment says "between rows" | Design 1 and the files list |
| 15 | Nit | The AR row said "vault search"; one row where the design asks for one each | "Search, in every scope"; Call 9 |
| 16 | Nit | Fact 3's mutation needs a second run | Fact 3's partner runs the closure twice through the seat's `Point::End` hook |

What the red team found sound, by its own reading: the three closures and `&plan` with cloned parameters; one statement per read; the reader registers the filter's function (`db.rs:483`); FTS refusals are mapped before the classifier sees them (fact 4); a token cancelled after the read answers `Cancelled` with no retire, and both hosts drop it; the Windows filter reads one page; the scan's walk commits once and a scan with no changes publishes no tree and no re-run; Call 3; closing #1718; no `lib.rs` change; no perf guard drives the moved reads.

The red team's process note: when the disk filled it read some files from the `C:\dev\slate` checkout after `git diff --quiet origin/main -- <path>` showed each identical to origin/main.

Not re-reviewed: this spec after the fold. The red team on the diff reads the final spec with the code.

## What delivery changed

### The core half (2026-12-20)

- **Fact 3's partner fails the filter's own statement, not the seat's end.** The spec planned the seat's hook at `Point::End`. A failed end keeps the answer the read already gave and runs nothing again (`read_seat.rs`, `read_on_seat`: "The read's answer was already read, so nothing runs again"; CB-45b's fact 4, last case), so that hook could not run the closure twice. `a_filter_read_that_runs_twice_answers_as_one_run` instead replaces `slate_effective_name_key` on the read connection with a function that answers a disk error. The filter's statement then fails there after its parameters are bound, the read connection is retired, and the same call runs again on the session's connection. Two mutations turn it red: one that drains the plan's bound parameters on the first run (the second run answers `InvalidParameterCount(5, 8)`), and one that moves the whole plan into the first run (the second run lists every file; this one also covers `untagged_files`, whose plan binds no parameter).
- **Fact 8 gained a case cancelled between two rows.** A statement SQLite interrupts is halted by SQLite itself and is not busy afterwards, so the spec's mutation (`std::mem::forget` on the closure's `Rows`) stays green on the path cancelled inside the statement (run: `forget_search_on_error`, green). The fact now also cancels the token as the read connection returns the statement's first row (SQLite's row trace on the read connection), so the search's own check between rows answers with the statement stepped and not at its end. The `forget` mutation is red there ("after a search of Vault cancelled between rows: the read connection is open and idle", `Some(false)`). For the filter, whose loop reads its statement to the end, the mutation that turns the check red stops one row past the page and forgets the rows.
- **One more test file is edited: `crates/slate-core/src/session/tests/read_connection.rs`.** Three of CB-45b's helpers became `pub(super)` (`CANCELLED_ANSWER_BOUND`, `truncate_checkpoint`, `read_connection_is_idle`), so fact 5 and fact 8 reuse them. In `tree_read_connection.rs`, `root_notes` became `pub(super)` with the helpers the spec named.
- **Fact 5 holds what the search waits for inside its own scope**, and releases it before the scope ends, so a search that never stops waiting fails the fact at its bound and cannot hang the run (the first draft held them outside and hung on main).
- **Fact 9's three outcomes, as run:** a note renamed to a later name is listed under both names (`a b c e m y z zz`, with a note added by the scan listed too, and totals 6 then 7, "7 results."); a note renamed to an earlier name is listed under neither; a note whose title moved its key later is listed twice under its one path (`a b c e m b z`).
- **Mutations, one build, each switched at run time** (`E/apply-mutations.py`, `E/mutations.txt`; never committed): the plan's parameters drained (fact 3, red); the plan moved (fact 3, red); the refusal mapped after the seat's classifier (fact 4, red by its deadline); the search's token not passed to the seat (fact 5, red: `Err(Timeout)` waiting for the seat); the parse moved into the read (fact 7, red by its deadline); `forget` between rows (fact 8, red); `forget` on the error path (fact 8, green, as said above); the filter stopped one row past its page with its rows forgotten (fact 8, red); the statement counter's hook on the read connection removed (fact 10, red: the three search members name 0 statements). Facts 1, 2, 9 and 11 are red on main (`E/facts-red-on-main.txt`).

### The Windows twins (2026-12-20)

Built and run on this desktop: `dotnet build apps/slate-windows/SlateWindows.slnx --configuration Release`, 0 errors; then the filter `FullyQualifiedName~FilesSidebarReadConnectionTests|FullyQualifiedName~SearchOverlayReadConnectionTests|FullyQualifiedName~ATagReachedDuringARescanKeepsTheFilterThroughTheTagReload` under the desktop lock, once with main's native library and once with head's (the FFI surface did not change, so one test build serves both). On main's library the ten new or rewritten facts fail, each at its 2,500 ms deadline ("took 25xx ms while the scan held the session's connection"), and CB-45c's nine facts in the same classes pass (`E/twins-red-on-main.txt`). On head's library 19 of 19 pass (`E/twins-green-on-head.txt`).

- **W6's sentence.** The spec expected "File list, N items. Filtered by tag T." A tag with no whitespace takes the `#tag` query path and announces `FileListCount(n, null)` with no tag clause (`FilesSidebarViewModel.cs:1401-1405`, `FilesSidebarViewModel.Filter.cs:738-740`); only a tag with whitespace sets `ScopeTag`. W6 uses the tag "gone words", so the tag clause is spoken.
- **W7's hold is a stand-in.** Core has no seam that parks inside a trash while it holds the session's connection (`session.rs:17524`, `:14635-14690`), and `TrashWorkerStartingForTesting` parks before core. W7 holds the connection with a held scan and starts the trash under it. The diff red team confirmed the premise by reading: a trash takes the structural locks, then waits on the session's connection, and takes no seat while holding it. What W7 cannot prove is how long a real trash holds the connection.
- **W3, W4 and W8 run on the lifecycle harness** (`RescanTests.Harness`), because `SearchResultOpened` is composed only in `VaultLifecycleViewModel.Search_OpenRequested`. The spec named a bare `SearchOverlayViewModel` over a `VaultSearchSource`.
- **W2 has a twin** for a scan that leaves the total alone (`AFilterTypedDuringARescanSaysNothingMoreWhenTheTotalHolds`): the re-sync speaks nothing.

### The NVDA pass, steps 0f to 0h (2026-12-20)

Run by an Opus worker under the desktop lock, in holds of at most 30 minutes, with home-runner jobs in progress beside it by the lead's ruling of that day (each hold's times and the jobs beside it are in `E/nvda/results.md`). Base is main's Release app; head is the same app with this branch's native library (no Windows product file differs). Each build ran on a scratch vault of 20,000 large notes, on a device-state root of its own, with the vault watcher off; the rescan is the palette's Files: Refresh, 13 to 15 s. Every outside change was made before Refresh's Enter. Phrases are NVDA's `SPEAK` lines. The Refresh sentence below is "Files refreshed. N new or changed, R removed; changes from other Slate sessions were not counted."

**0f, the sequences.** Each ran on both builds and each matched the table in "Expected NVDA phrases, base and head".

| Sequence | Base | Head |
|---|---|---|
| F1, the scan adds a match | nothing during the scan; then "File list, 3 items", then the Refresh sentence | 1.7 s after Refresh's Enter: "File list, 2 items"; after the scan the Refresh sentence, then "File list, 3 items" |
| F2, the total holds | after the scan "File list, 2 items", then the Refresh sentence | 1.9 s after Enter: "File list, 2 items"; after the scan the Refresh sentence and no second count |
| F3, a tag reached in the Tags tree (`a0tag`) | the row "a0tag, 2 files" at once; after the scan "File list, 3 items", then the Refresh sentence | the row, then "File list, 2 items" 1.7 s after Enter; after the scan the Refresh sentence, then "File list, 3 items" |
| F3, a tag with whitespace (`zz pair`) | after the scan "File list, 3 items. Filtered by tag zz pair.", then the Refresh sentence | 1.7 s after Enter: "File list, 2 items. Filtered by tag zz pair."; after the scan the Refresh sentence, then "File list, 3 items. Filtered by tag zz pair." |
| F4, the scan removes a match | the row not reachable during the scan; after it "File list, 2 items", then the Refresh sentence | 1.6 s after Enter: "File list, 3 items"; Down onto the removed note's row: "Selected: fd4-two.md" and a tab named after it; Enter: "Could not reopen fd4-two.md: The system cannot find the file specified. (os error 2)"; after the scan "File list, 2 items" and the Refresh sentence; the tab reads "fd4-two, missing from disk" with nothing spoken |
| F5, a tag activated in the editor (`#fe5tag`, Ctrl+Enter) | after the scan "File list, 3 items", then the Refresh sentence | 1.0 s after Enter: "File list, 2 items"; after the scan "File list, 3 items", then the Refresh sentence |
| S1, the scan adds a match | after the scan "Search returned 3 results.", then the Refresh sentence | 2.2 s after Enter: "Search returned 2 results."; after the scan the Refresh sentence is spoken with the overlay open, and the rows stay at 2 with no new count |
| S2, Enter on a result the scan removes | not reachable during the scan | "Search returned 3 results."; Enter on the row: "Could not reopen sb2-two.md: The system cannot find the file specified. (os error 2)" |
| S3, the overlay reopened after the scan | "Search returned 3 results." | "Search returned 3 results." |
| S4, a tag activated in the reading view | after the scan "Search returned 3 results." | 1.1 s after Enter: "Search returned 2 results."; the rows stay at 2 after the scan |
| S5, Enter on a result whose note was rewritten | not reachable during the scan | "Opened se5-one.md, line 6: …The old text says sxeword beside apples." where the note's line 6 now reads "Now the new text says sxeword beside oranges." |

What the pass settled that the table left open:

- **The order of the corrected count and the Refresh sentence is not fixed.** On head the Refresh sentence came first in F1, F3 and F4's first run, and the count came first in F5 and F4's second run. On base the count came first each time.
- **The Refresh sentence is spoken with the search overlay open** (S1, S4, S5).
- **The "Could not reopen" detail** is the operating system's text, as #2115 records.
- **S5's line number is the note's as it is now** (6; the old text was on line 4), spoken beside the snippet the index held: found item 10, seen.
- **F5 with a tag that has whitespace cannot be run from the editor.** Ctrl+Enter activates only an authored `#tag`; on a frontmatter tag both builds say "Nothing to activate at cursor."
- **"Filtering files…" and "Searching" were not spoken** on either build.

**0g, each command on a filter row whose note the scan removed** (head, 5 to 8 s into the scan):

| Command | What happened | Spoken |
|---|---|---|
| Down onto the row | the row is selected and a tab opens; after the re-sync it reads "<name>, missing from disk", silently | "Selected: gd1-note.md" |
| Enter | not opened | "Could not reopen gd3-note.md: The system cannot find the file specified. (os error 2)" |
| Copy Path | the removed note's path on the clipboard | "Copied path for gd1-note.md." then "Copied." |
| Copy Wikilink | clipboard unchanged | "Could not create a wikilink for this file." |
| Pin to Top of Folder | the removed note pinned | "Pinned gd2-note.md." |
| Add to Shortcuts | a shortcut to the removed note | "Added gd2-note.md, file shortcut to shortcuts." |
| Rename, F2 on the row | no name field | nothing |
| Rename, from the palette | no name field | "Rename failed: destination equals source" |
| Move to Trash | nothing trashed | "Wait for the current file operation to finish." |
| Duplicate | nothing duplicated | "Could not duplicate gd6-note.md: The system cannot find the file specified. (os error 2)" |
| Reveal in File Explorer | File Explorer opened at its default folder | Slate said nothing |

None of these commands is changed by CB-45d; each does the same on main for a row that outlives its note. Reveal, Pin, Add to Shortcuts and Rename are filed as #2189 (found item 14). Copy wikilink answered during the scan, where AR-85 says it waits: it answered because the file was already gone from disk.

**0h, which of Slate's own changes a typed filter can meet** (both builds; time from the change's last key to its own sentence, base and head):

| Change | Can a filter be typed while it runs? | Time | Base | Head |
|---|---|---|---|---|
| One note to the Recycle Bin | no: it ends first | 126 ms, 136 ms | "Moved tq1.md to the Recycle Bin.", then "File list, 1 item" | the same |
| A folder of 2,000 notes to the Recycle Bin (F6) | yes | 0.89 s, 0.80 s | "Moving items to the Recycle Bin…", "Moved bulk to the Recycle Bin.", then "File list, 0 items" | "Moving items to the Recycle Bin…", "File list, 2000 items", "Moved bulk to the Recycle Bin."; no count after it, and the list holds 0 rows |
| A batch of two folders of 500 and one note to the Recycle Bin | yes | 0.55 s, 0.60 s | "Moved 3 items to the Recycle Bin.", then "File list, 0 items" | "File list, 500 items", then "Moved 3 items to the Recycle Bin."; no count after it |
| A batch move of a folder of 1,000 notes and one note | no: the window's thread is held (a UI Automation read took 1,024 ms and 865 ms) | 1.62 s, 1.87 s | "Moved 2 items to dest." | the same |
| A rename of a folder of 2,000 notes | no: the window's thread is held for 11 s | 10.53 s, 10.79 s | "Renamed ren to ren2." | the same |
| An import of a folder of 2,000 notes | yes | 19.4 s, 22.6 s | "File list, 49 items" during it, "Copied 2,000 files and 1 folder to dest.", no count after it | "File list, 42 items" during it, the same sentence, no count after it |

- **F6 is as the owner's part 3 accepted it:** on head a filter typed while a folder or a batch goes to the Recycle Bin speaks the count from before the change, the change's sentence follows, and no second count is spoken. On base the filter waits for the change and speaks the count after it.
- **An import does not hold the session's connection for its length**, so on main too a typed filter speaks a count of the notes copied so far and nothing after the import. CB-45d does not change it; AR-86 says it.
- **A rename and a batch move hold the window's thread**, so no filter meets them. That is on main and is filed as #2190 (found item 15).
- **W7 stays as written:** a trash is a change a typed filter can meet. Its hold is still a stand-in (above).

The pass moved five items from each of its two scratch vaults to the Recycle Bin (one folder of 2,000 notes, two of 500 and two notes each), which the lead allowed; the bin was not emptied. Two early holds stopped before Slate started because an elevated console of another program held the foreground; later holds took the foreground without help. No modifier key was held at the end of any hold.

### The diff red team's fixes (2026-12-20, commit 908125a8)

- Fact 5's first case accepts the log `[WaitingForSeat]` and the log `[WaitingForSeat, ServedByMain(SeatBusy)]`. The seat's wait is 250 ms of real time, so a fact thread that reads the log late finds the search already sent to the session's connection, whose wait the token ends too.
- Fact 8's untagged page reads one of two untagged notes and leaves a cursor, so a statement left stepping there is caught. Its trace guard no longer panics when the read connection is gone.
- `read_seat.rs` joins the file list for one comment: the reason `sqlite_failure` gives for fixed statements now names every read on the seat.
- Recorded, not changed: a typed tag over SQLite's 50,000-byte LIKE pattern limit retires the read connection on each call and is answered from the session's connection, as Call 10's damaged index is.
- Recorded on #2186: the Mac's sidebar filter calls core on the main actor, so after CB-45d a filter keystroke beside a back-to-back reader can block the window for the seat's 250 ms with no scan running.

## Diff red team record

One fresh Opus xhigh pass on the diff, 2026-12-20, before Codex. Brief: read-only on the worktree at a28d348d plus the merge of origin/main (06d5fa1c); eight attack areas (the moved reads run twice, callers, snapshots, cancellation and errors, the facts, the Swift twins, contention, what the diff should have changed).

Result: no Blocker, no Major. Two Minor, four Nit, and one Nit it left out.

| # | Rank | Finding | What was done |
|---|---|---|---|
| 1 | Minor | The Mac's sidebar filter calls `filterFiles` and `untaggedFiles` on the main actor (`AppState.swift:7589`, `:7598`). After CB-45d those calls wait for the read seat, so beside a back-to-back reader the window can block up to 250 ms with no scan running. | Named on #2186 (comment 7890725086). #1954's comment already says the filter runs on the main actor. Goes into the PR's `not delivered` and the AR row's 250 ms sentence. No code change: the fair hand-over is #2186 (High). |
| 2 | Minor | Fact 5's first case asserted `log == [WaitingForSeat]`; a fact thread that reads the log more than 250 ms late finds `ServedByMain(SeatBusy)` too. | Fixed in 908125a8: both shapes are accepted, a read served by the read connection is not. |
| 3 | Nit | `vault_with_an_untagged_note`'s doc said it builds `tree_vault`'s notes. | Fixed in 908125a8. |
| 4 | Nit | Fact 8's untagged page had no rows, so it could not catch a statement left stepping. | Fixed in 908125a8: the vault has two untagged notes, the page reads one and leaves a cursor. |
| 5 | Nit | The `Untrace` guard's drop could panic while a failed fact unwinds. | Fixed in 908125a8: the trace helper answers whether there was a read connection, and the guard ignores it. |
| 6 | Nit | `read_seat.rs`'s comment on `sqlite_failure` named only Quick Open's statement as fixed. | Fixed in 908125a8 (one sentence; `read_seat.rs` joins the PR's file list). |
| 7 | Nit (left out by the red team) | A typed tag over SQLite's 50,000-byte LIKE pattern limit retires the read connection on each call; the answer is unchanged. | Recorded in "What delivery changed" as Call 10's class. No change. |

Examined and found sound by the red team: the closures run twice safely; every user-reachable FTS5 refusal in the bundled SQLite is in `FTS5_QUERY_REFUSALS`; error answers are unchanged for a refused query, the `File` scope, an empty query, a cancellation and a damaged index; no caller holds the session's connection or the seat (uniffi `lib.rs:1033/1073/2269`, the CLI, the benches, Bases); W7's premise (a trash waits on the session's connection and takes no seat while holding it); the Swift twins' labels and counts.

Not checked by the red team: no cargo, dotnet, Mac or NVDA runs; the FL4 50 ms filter budget on the read connection (0c: 43 ms median, 58 ms worst); whether the filter's assembled SQL evicts other statements from the read connection's 32-slot statement cache; steps 0f to 0h.

After the fixes: `cargo test -p slate-core --release --locked --lib -- search_read_connection read_connection statement_class`: 48 passed, 0 failed (`E/facts-after-redteam.txt`). `cargo clippy --all-targets --workspace --locked -- -D warnings`: clean. `cargo fmt --all -- --check`: clean.

## Codex record

The adversarial review of the branch's diff against origin/main (the companion's `adversarial-review`, `--base origin/main --scope branch`); each round's output is in `E/codex/`.

| Round | Head | Verdict | Points |
|---|---|---|---|
| 1 | 908125a8 (the code and the twins; this spec and AR-86 not yet in the diff) | approve | "No material shipping blocker found in the diff against origin/main." No material findings. It read the diff and ran no build or test |
| 2 | f039fb39 (with this spec and AR-86) | needs-attention | One point, medium, on the documents; "No additional code blocker found." AR-86 promised for the Mac what only Windows does: that a search result whose note is gone says so, and that a rewritten one speaks the old snippet. On the Mac a result whose editor takes the keys posts no "Opened" sentence (`M/AppState.swift:8813-8824`, pinned by `EditorFocusReturnTests`, #1378), and what it says for a note that is gone is not verified. Fixed: AR-86 says each host's behaviour; this spec's Mac consumer row and its #1954 list are corrected in place; #1954 has a correcting comment |
| 3 | cc301cc0 | approve | "Round 2 is closed: AR-86 and the corrected spec match each host's speech behavior and explicitly leave Mac missing-note speech unverified. No material blocker found against origin/main." No material findings. This row was added after the round, with nothing else changed |
