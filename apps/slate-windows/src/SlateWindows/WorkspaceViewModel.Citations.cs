// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Panels;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>
/// W4-5 (#737): the citation suite's workspace seam — the sheets, the
/// two chorded commands, and the ONE place in the whole application
/// that calls <c>SetBibliographySources</c>.
///
/// That single call site is feature contract 6: no panel VM, row VM,
/// overlay, command, or context-menu action may write. The suite is
/// otherwise entirely read-only, and a test asserts note bytes are
/// unchanged across a full exercise of both leaves.
/// </summary>
internal sealed partial class WorkspaceViewModel
{
    private CitationDetailsViewModel? _citationDetails;
    private CitationSummaryViewModel? _citationSummary;
    private FilesCitingViewModel? _filesCiting;
    private System.Windows.Input.ICommand? _openCitationSummaryCommand;
    private System.Windows.Input.ICommand? _jumpToBibliographyCommand;
    private System.Windows.Input.ICommand? _closeCitationDetailsCommand;
    private System.Windows.Input.ICommand? _closeCitationSummaryCommand;
    private System.Windows.Input.ICommand? _closeFilesCitingCommand;
    private bool _bibliographySeeded;

    /// <summary>The terminal seed outcome both citation leaves wait on
    /// and BRANCH on. A bare "ready" gate said only when seeding
    /// finished; the leaves also need to know whether it succeeded,
    /// because a failed seed must stop them reading core rather than
    /// merely let them through late (see
    /// <see cref="BibliographySeedOutcome.MayReadEntries"/>).</summary>
    private readonly BibliographySeed _bibliographySeed = new();

    /// <summary>The seeding task itself, kept rather than discarded so
    /// teardown and tests can observe it. It was fire-and-forget, which
    /// left the application's only write with no handle at all.
    /// </summary>
    private Task? _seedWork;

    /// <summary>The shell launcher the panels VM already allowlists
    /// through; shared so citation links cannot drift from link rows.
    /// </summary>
    private readonly Func<string, bool> _externalOpener;

    internal Task SeedWorkForTests => _seedWork ?? Task.CompletedTask;

    /// <summary>Non-null while the details overlay is open.</summary>
    public CitationDetailsViewModel? CitationDetails
    {
        get => _citationDetails;
        private set => SetField(ref _citationDetails, value);
    }

    /// <summary>Non-null while the summary sheet is open.</summary>
    public CitationSummaryViewModel? CitationSummary
    {
        get => _citationSummary;
        private set => SetField(ref _citationSummary, value);
    }

    /// <summary>Non-null while the files-citing sheet is open.</summary>
    public FilesCitingViewModel? FilesCiting
    {
        get => _filesCiting;
        private set => SetField(ref _filesCiting, value);
    }

    public System.Windows.Input.ICommand OpenCitationSummaryCommand =>
        _openCitationSummaryCommand ??= new RelayCommand(
            _ => OpenCitationSummary(), _ => true);

    /// <summary>Ctrl+J. Enabled only while a citation is expanded —
    /// mirroring mac, whose command is disabled when nothing is
    /// expanded (there is no key to jump to otherwise).</summary>
    public System.Windows.Input.ICommand JumpToBibliographyCommand =>
        _jumpToBibliographyCommand ??= new RelayCommand(
            _ => JumpToBibliography(), _ => CitationDetails is not null);

    public System.Windows.Input.ICommand CloseCitationDetailsCommand =>
        _closeCitationDetailsCommand ??= new RelayCommand(
            _ => CitationDetails = null, _ => true);

    public System.Windows.Input.ICommand CloseCitationSummaryCommand =>
        _closeCitationSummaryCommand ??= new RelayCommand(
            _ => CitationSummary = null, _ => true);

    public System.Windows.Input.ICommand CloseFilesCitingCommand =>
        _closeFilesCitingCommand ??= new RelayCommand(
            _ =>
            {
                FilesCiting?.Shutdown();
                FilesCiting = null;
            },
            _ => true);

    /// <summary>Seed the bibliography from the vault's own citation
    /// config, ONCE per vault open, off the UI thread.
    ///
    /// Core's <c>set_bibliography_sources</c> is ALL-OR-NOTHING: one
    /// unreadable source aborts the whole call, so nothing loads.
    /// That is a vault-health condition, not a fatal error — the vault
    /// still opens, the citations leaf still renders placeholders, and
    /// the bibliography leaf shows a notice naming the source
    /// (contract 5). Success and failure are BOTH silent: vault open
    /// must never speak unsolicited bibliography copy (§2.6).</summary>
    internal void SeedBibliographySources(bool synchronousForTests = false)
    {
        if (_bibliographySeeded)
        {
            return;
        }
        _bibliographySeeded = true;

        if (synchronousForTests)
        {
            BibliographySeedOutcome outcome = ReadAndSeedSources();
            // Settle BEFORE publishing: a leaf that reacts to the
            // publish must never observe an unsettled seed.
            _bibliographySeed.Complete(outcome);
            Bibliography.ApplySeedOutcome(outcome);
            return;
        }
        // Marshal the outcome back the way the panel schedulers do —
        // captured on the UI thread here, at construction time.
        SynchronizationContext? uiContext = SynchronizationContext.Current;
        _seedWork = Task.Run(() =>
        {
            // Teardown can settle the seed as Cancelled while this body
            // is still queued. SetBibliographySources is the ONLY write
            // this application performs (contract 6); starting it into
            // a vault that is closing leaves a completed write behind a
            // disposed workspace. The window between this check and the
            // call is closed by uniffi's call counter, which throws
            // rather than touching freed memory.
            if (_bibliographySeed.Outcome is { Status: BibliographySeedStatus.Cancelled })
            {
                return;
            }
            BibliographySeedOutcomeHolder holder = default;
            try
            {
                holder = new BibliographySeedOutcomeHolder(ReadAndSeedSources());
            }
            finally
            {
                // Settle AND publish on EVERY path. Settling alone left
                // a fatal-exception path where the seed said Failed but
                // ApplySeedOutcome never ran, because the exception
                // propagated past the publish below — the leaf then
                // showed "0 entries" with no notice, no error and no
                // "no sources" state: contract 5 satisfied on the
                // ordinary failure path and silently broken on this one.
                _bibliographySeed.Complete(
                    holder.Outcome
                        ?? new BibliographySeedOutcome(
                            BibliographySeedStatus.Failed, []));
                BibliographySeedOutcome settled = _bibliographySeed.Outcome!;
                if (uiContext is null)
                {
                    Bibliography.ApplySeedOutcome(settled);
                }
                else
                {
                    uiContext.Post(_ => Bibliography.ApplySeedOutcome(settled), null);
                }
            }
        });
    }

    /// <summary>Lets the finally block distinguish "the body produced
    /// an outcome" from "the body died before producing one" without
    /// catching fatal exceptions it has no business handling.</summary>
    private readonly struct BibliographySeedOutcomeHolder(BibliographySeedOutcome outcome)
    {
        public BibliographySeedOutcome? Outcome { get; } = outcome;
    }

    /// <summary>The seed body, shared by the sync and async paths so
    /// the test mode cannot drift from production.</summary>
    /// <summary>Fires inside the seed body, so a test can observe WHICH
    /// THREAD the vault's only write ran on. The same shape as the
    /// panels' InterleaveForTests hook.</summary>
    internal Action? SeedInterleaveForTests { get; set; }

    private BibliographySeedOutcome ReadAndSeedSources()
    {
        SeedInterleaveForTests?.Invoke();
        var notices = new List<string>();
        try
        {
            BibliographySource[] sources = _session.CitationsPrefs().Sources;
            // An EMPTY source list is still pushed to core (#1082).
            // bibliography_entries outlives the session and the
            // in-memory index is rebuilt from it at open, so a config
            // that no longer names any source would otherwise leave the
            // PREVIOUS session's entries resolving as current — the
            // same lie a failed seed used to tell, reached by removing
            // the sources instead of breaking them. Pushing the empty
            // list clears the table; skipping the call left it.
            foreach (BibLoadWarning warning in _session.SetBibliographySources(sources))
            {
                // Verbatim, naming the source — never swallowed.
                notices.Add($"{warning.SourcePath}: {warning.Message}");
            }
            if (sources.Length == 0)
            {
                return new BibliographySeedOutcome(
                    BibliographySeedStatus.NoSources, notices);
            }
        }
        catch (Exception exception) when (
            exception is not OutOfMemoryException
                and not StackOverflowException
                and not AccessViolationException)
        {
            notices.Add(FailureDetail.Of(exception));
            // Core's set_bibliography_sources is ALL-OR-NOTHING, and
            // since #1082 a failure also CLEARS the table and index
            // rather than leaving the previous session's entries live.
            // Failed still says the leaves must not read them (D-13):
            // core is now honest about having nothing, and the leaf
            // reports the reason instead of rendering an empty library
            // as though the vault had none.
            return new BibliographySeedOutcome(
                BibliographySeedStatus.Failed, notices);
        }
        return new BibliographySeedOutcome(BibliographySeedStatus.Seeded, notices);
    }

    /// <summary>Window-supplied modal admission for the citation summary
    /// (#1118, the TemplateOpenAdmission shape): consults
    /// <c>ModalSurfaces.DecideCitationSummaryOpen</c> and performs any
    /// dismissal it calls for, inside the open, so every opener passes
    /// one gate. Consulted at the request, and again when a parked
    /// request (loading in flight, or made inside a workspace action) is
    /// answered: at the publish, or at the end of the workspace action
    /// whose pumped frame received the publish or the press, so never
    /// from inside an unsaved-changes prompt or its save (plan 47
    /// CB-46). Null (headless tests) admits.</summary>
    internal Func<bool>? CitationSummaryOpenAdmission { get; set; }

    /// <summary>Ctrl+Shift+J (mac ⇧⌘J): the note's citation summary.
    /// Counts come from the leaf's already-published rows and
    /// references, with no re-read, so the sheet can never disagree
    /// with the panel behind it (contract 12).
    ///
    /// Deferred while the leaf is still loading: the sheet's own name is
    /// read on appear, so opening early announced "Citation Summary.
    /// This note has no citations." for a note that has eight, with the
    /// walk-through disabled and no re-read to correct it. Citation
    /// loads are gated on the seed, so the pre-publish window is a
    /// perfectly ordinary one at startup. Deferred as well while a
    /// workspace action runs, which may put another note under the
    /// sheet before it ends.</summary>
    internal void OpenCitationSummary()
    {
        if (CitationSummaryOpenAdmission?.Invoke() == false)
        {
            return;
        }

        if (Citations.IsLoading || _persistenceBatchDepth > 0)
        {
            // DEFER, never drop: a keypress that produces nothing reads
            // as a dead key, which is the same failure the Ctrl+J
            // design forbids.
            //
            // Plan 47 CB-46 (#1988, red team finding 3): a press inside a
            // workspace action is deferred too, loaded or not. It can only
            // arrive through a frame the action pumps (the save the
            // unsaved-changes prompt's Yes runs, with the window enabled),
            // and the action may then put another note under the sheet. The
            // action's end answers it, or drops it if the note changed
            // (DropParkedSummaryIfNoteChanged).
            //
            // The parked request carries the NOTE IT WAS ASKED ABOUT.
            // Without that it fired on the next publish of whatever was
            // current by then — and since a superseded publish is
            // discarded before the event is raised, the answer was
            // GUARANTEED to come from a later, unrelated load. The
            // sheet then opened describing a different note, and its
            // name is read on appear, so those counts were spoken as
            // the answer.
            //
            // Fields rather than a captured local on purpose: a closure
            // over a local makes each subscription a distinct delegate,
            // so the -= dedupe would silently stop matching and repeat
            // presses would stack handlers.
            _parkedSummaryPath = Citations.Path;
            _parkedSummaryTab = ActiveGroup.ActiveTab;
            if (!_summaryParked)
            {
                _summaryParked = true;
                Citations.RowsPublished += OpenSummaryWhenPublished;
            }
            return;
        }
        CitationSummary = new CitationSummaryViewModel(
            Citations.Rows.Count,
            Citations.References,
            _announce,
            () => CitationSummary = null);
        // W7-7 R-8 (#1251): the sheet opens on its Walk/Done button, where
        // its name is not read, so it says its counts. Both the immediate
        // and the parked (on-publish) open land here.
        CitationSummary.SheetShown();
    }

    /// <summary>Open the details overlay for a rendered citation row. It
    /// announces what it expanded once shown (W7-7 R-8): focus lands on
    /// Close, where the overlay's name is not read.</summary>
    internal void OpenCitationDetails(CitationRowViewModel row, object? returnFocusToken = null)
    {
        if (row.Rendered is not { } rendered)
        {
            // A placeholder row has no rendered citation to expand:
            // core never looked one up, so there is nothing honest to
            // show (contract 2).
            return;
        }
        var sheet = CitationDetailsViewModel.FromRendered(
            rendered, row.Reference, returnFocusToken);
        CitationDetails = sheet;
        sheet.SheetShown(_announce);
    }

    /// <summary>Open the details overlay for a bibliography entry; it
    /// announces the entry once shown (W7-7 R-8).</summary>
    internal void OpenEntryDetails(BibEntry entry, object? returnFocusToken = null)
    {
        var sheet = CitationDetailsViewModel.FromEntry(entry, returnFocusToken);
        CitationDetails = sheet;
        sheet.SheetShown(_announce);
    }

    private System.Windows.Input.ICommand? _openCitationLinkCommand;

    /// <summary>
    /// Open a citation field's target — the DOI or URL of an expanded
    /// entry. `CitationField.LinkTarget` was populated for both and
    /// rendered as inert text, so a DOI could be read but never
    /// followed; mac renders both as real links
    /// (CitationPopover.swift:139-152). Routed through
    /// <see cref="ExternalLinkPolicy"/> — the one allowlist every
    /// shell hand-off shares — so a hostile `.bib` cannot smuggle a
    /// `file:` or `javascript:` target in.
    /// </summary>
    public System.Windows.Input.ICommand OpenCitationLinkCommand =>
        _openCitationLinkCommand ??= new RelayCommand(
            parameter => OpenCitationLink(parameter as string),
            parameter => parameter is string { Length: > 0 });

    private void OpenCitationLink(string? target)
    {
        if (target is not { Length: > 0 })
        {
            return;
        }
        if (!ExternalLinkPolicy.IsLaunchable(target))
        {
            _announce(new A11yEvent.ExternalLinkUnsupported(target));
            return;
        }
        _announce(_externalOpener(target)
            ? new A11yEvent.ExternalLinkOpened()
            : new A11yEvent.ExternalLinkFailed(target));
    }

    private System.Windows.Input.ICommand? _reloadBibliographyCommand;

    /// <summary>
    /// Re-seed the sources and reload both segments.
    ///
    /// Seeding was once-per-vault-open and <c>ForceReload</c> had no
    /// caller at all, so the whole recovery story was "close the vault
    /// and open it again": a user who saw "library.bib: no such file",
    /// fixed the path in slate.json, and came back had no way to retry.
    /// Re-seeding is what makes the retry real — reloading alone would
    /// re-read the same stale index.
    /// </summary>
    /// <summary>Refused while the initial seed is still in flight, and
    /// while a previous reload is running. Two concurrent
    /// SetBibliographySources calls commit their DB write and their
    /// index rebuild under SEPARATE locks, so they can land in opposite
    /// orders and leave core's table describing one attempt while its
    /// in-memory index describes the other — the two citation surfaces
    /// would then disagree about whether an entry exists.</summary>
    public System.Windows.Input.ICommand ReloadBibliographyCommand =>
        _reloadBibliographyCommand ??= new RelayCommand(
            _ => ReloadBibliography(),
            _ => _bibliographySeed.Outcome is not null && !_reloadInFlight);

    private bool _reloadInFlight;

    private string? _parkedSummaryPath;
    private bool _summaryParked;

    /// <summary>Plan 47 CB-11 (#1714): the tab the citations leaf followed
    /// when the press was parked. A rename moves the press only with this
    /// tab (<see cref="ParkedSummaryCanFollow"/>).</summary>
    private WorkspaceTabViewModel? _parkedSummaryTab;

    /// <summary>WB-23 (#1314): how often the parked press was answered. A
    /// publish inside a workspace action leaves the answer to the action's
    /// end and is not counted (plan 47 CB-46).</summary>
    internal int OpenSummaryWhenPublishedInvokedForTests { get; private set; }

    /// <summary>Plan 47 CB-46 (#1988, red team finding 2): a save the
    /// unsaved-changes prompt's Yes ran inside the current workspace action
    /// failed, and the open or close was refused (<see cref="AdmitDirtyTab"/>,
    /// <see cref="CloseActivePane"/>). Read and cleared at the action's
    /// end.</summary>
    private bool _actionRefusedByAFailedSave;

    /// <summary>WB-23 (#1314): the citations leaf no longer shows the note a
    /// parked press asked about (a close, a board or base, another note —
    /// even one left again before any publish, WD10): the press is dropped
    /// and its handler unsubscribed. Nothing publishes for "no note", so a
    /// park left armed was answered by a reopen's first publish, opening a
    /// modal and speaking its counts with nobody having pressed anything
    /// (contract 40 R-8, OD-12). Judged where a workspace action ends — the
    /// boundary's own sync — never at a transient "no note" inside one (a
    /// split pane's close hands the leaf back to the same note); a publish
    /// landing in between still meets the handler's own note check.</summary>
    private void DropParkedSummaryIfNoteChanged()
    {
        if (_persistenceBatchDepth > 0)
        {
            return;
        }
        // Plan 47 CB-46 (#1988, red team finding 2): the action, an open or a
        // close, ended refused by a failed save, whose "Save blocked" line the
        // summary's own would cut. The press is dropped like a press whose
        // note was left; the reader presses again after hearing the failure.
        bool refusedByAFailedSave = _actionRefusedByAFailedSave;
        _actionRefusedByAFailedSave = false;
        if (_summaryParked
            && (refusedByAFailedSave
                || !string.Equals(Citations.Path, _parkedSummaryPath, StringComparison.Ordinal)))
        {
            Citations.RowsPublished -= OpenSummaryWhenPublished;
            _summaryParked = false;
            _parkedSummaryPath = null;
            _parkedSummaryTab = null;
        }
        else if (_summaryParked
            && _parkedSummaryTab is { } closed
            && !Groups.SelectMany(group => group.Tabs).Any(tab => ReferenceEquals(tab, closed)))
        {
            // CB-11 (#1714): the tab the press was parked on has closed and
            // the leaf stayed on the path (a split pane's close hands it to
            // the pane on the same note). The tab the leaf now follows takes
            // the press over only when it holds the same note, so a later
            // rename moves the press with it. Another note at that path
            // does not: the press is left with no tab, and a rename drops it.
            WorkspaceTabViewModel? successor = ActiveGroup.ActiveTab;
            _parkedSummaryTab = successor is not null && HoldTheSameNote(successor, closed)
                ? successor
                : null;
        }
        if (_summaryParked && !Citations.IsLoading)
        {
            // Plan 47 CB-46 (#1988): the press survived the checks above, so
            // the leaf is on the note it asked about and has published it.
            // Either the load published while the action was pumping (an
            // unsaved-changes prompt, its save, a settling save), or the
            // press was made inside the action with the leaf loaded (red
            // team finding 3); outside an action a publish answers a park at
            // once. The action is over and the prompt gone, so it is
            // answered now. A leaf loading again (a rename the action made)
            // keeps the press for that load's publish.
            AnswerParkedSummary(published: null);
        }
    }

    /// <summary>Plan 47 CB-11 (#1714): two tabs at one path are proved to
    /// hold the same note when they hold the same saved version: the same
    /// baseline hash and the same file identity, both known. Tabs of one
    /// note are kept so by the workspace's mirroring
    /// (<see cref="MirrorSamePathDocumentState"/>). Two different notes at
    /// one path are different files, so their identities differ even when
    /// their bytes match. Without a hash or an identity nothing is proved,
    /// and the press falls back to main's drop.</summary>
    private static bool HoldTheSameNote(WorkspaceTabViewModel tab, WorkspaceTabViewModel other) =>
        tab.SavedContentHash is string hash
        && string.Equals(hash, other.SavedContentHash, StringComparison.Ordinal)
        && tab.FileIdentity is string identity
        && string.Equals(identity, other.FileIdentity, StringComparison.Ordinal);

    /// <summary>Plan 47 CB-11 (#1714): a rename is about to move
    /// <paramref name="tab"/> to <paramref name="destination"/> in place. A
    /// press goes with the tab it was parked on, the tab the citations leaf
    /// followed when the reader pressed, so the sync that follows the rename
    /// finds the leaf still on the note the press asked about. The leaf
    /// loads the note again at its new path, and that load's publish
    /// answers the press. Called before the tab moves, by Slate's own
    /// rename and by another session's (the change feed's), each of which
    /// syncs the panels once its tabs have moved.
    ///
    /// The tab is the press's owner, not the path and not whichever tab is
    /// active: two tabs at one path can be different notes for a while
    /// (another session moved one away and this window renamed a second
    /// into the freed name), the reader can activate either, and a feed can
    /// move one tab onto another's path before it moves the other. Any other
    /// tab moves nothing here; if the leaf then shows another path, the
    /// sync drops the press, as it drops it when the reader leaves the note.
    /// When the press's tab closes and the leaf stays on the note (a split
    /// pane's close), the tab the leaf then follows takes the press over
    /// (<see cref="DropParkedSummaryIfNoteChanged"/>).
    /// The leaf's path is compared, not the tab's: the press was parked under
    /// the leaf's spelling, and a re-seat respells the tab before the leaf
    /// follows it (<see cref="RetargetForReseat"/>). A destination that is
    /// not a note moves nothing
    /// either: the index has no note row there, so a load at that path
    /// would answer the press with no citations. And the file the rename
    /// moved must be the version the tab holds, or the press stays behind
    /// and the sync drops it, as on main: each caller proves that its own
    /// way.</summary>
    private bool ParkedSummaryCanFollow(WorkspaceTabViewModel tab, string destination) =>
        _summaryParked
        && ReferenceEquals(tab, _parkedSummaryTab)
        && string.Equals(Citations.Path, _parkedSummaryPath, StringComparison.Ordinal)
        && CoreDocumentClassification.IsMarkdown(destination);

    /// <summary>Plan 47 CB-11 (#1714): Slate's own rename, move, undo or
    /// redo. It moves whatever file is at the path, and another session
    /// can have put a different note there before this window's rescan,
    /// so the moved file is proved the tab's version by the index, which
    /// the rename has already moved (<see cref="IndexHoldsTheTabsVersion"/>).</summary>
    private void FollowParkedSummaryThroughOwnRename(WorkspaceTabViewModel tab, string destination)
    {
        if (ParkedSummaryCanFollow(tab, destination) && IndexHoldsTheTabsVersion(tab, destination))
        {
            _parkedSummaryPath = destination;
        }
    }

    /// <summary>Plan 47 CB-11 (#1714): another session's rename, applied
    /// from the change feed. The feed's plan moves a tab when its saved
    /// baseline or its stale mark is the record's hash, which is the hash
    /// this window was shown at the origin; a window that coalesces another
    /// session's deletion, re-creation and rename of the path keeps it, so
    /// the tab can be moved onto a different note's file. The press goes
    /// only when the moved file is proved the tab's version: the record's
    /// hash and the window's present hash for the destination are both
    /// the tab's saved baseline. No core call runs here: the feed is
    /// applied inside a rescan's re-sync.</summary>
    private void FollowParkedSummaryThroughFeed(
        WorkspaceTabViewModel tab, string destination, FeedRename rename)
    {
        if (ParkedSummaryCanFollow(tab, destination)
            && tab.SavedContentHash is string baseline
            && string.Equals(baseline, rename.FromHash, StringComparison.Ordinal)
            && string.Equals(baseline, rename.ToHash, StringComparison.Ordinal))
        {
            _parkedSummaryPath = destination;
        }
    }

    /// <summary>Plan 47 CB-46 46-63c (#1989): a re-seat is about to respell
    /// <paramref name="tab"/> onto <paramref name="stored"/>, its file's
    /// stored spelling. It is the same note under a new spelling, so the
    /// press goes with its tab and needs no proof of the file's version, and
    /// the citations leaf, which follows the re-seat next, answers it from
    /// its load under the new spelling.</summary>
    private void FollowParkedSummaryThroughReseat(WorkspaceTabViewModel tab, string stored)
    {
        if (ParkedSummaryCanFollow(tab, stored))
        {
            _parkedSummaryPath = stored;
        }
    }

    /// <summary>Plan 47 CB-11 (#1714): the file a rename this window made
    /// moved to <paramref name="path"/> is the version <paramref name="tab"/>
    /// holds: the index, which the rename has already moved, has the tab's
    /// saved baseline at the new path. A rename moves whatever file is at
    /// the path, and another session can have put a different note there
    /// before this window's rescan; the tab is then moved onto that note's
    /// file (as on main), but the press does not go with it. A tab with no
    /// baseline, or an index that cannot be read, proves nothing, and the
    /// press falls back to main's drop. The read runs on the dispatcher,
    /// once per rename, only while a press is parked and its own tab
    /// moves. Plan 47 CB-46 (#1989): it runs too once per re-seat of a
    /// clean Markdown tab by a file event, after the tab took the file's bytes
    /// (<see cref="ReseatMissingTabs"/>).</summary>
    private bool IndexHoldsTheTabsVersion(WorkspaceTabViewModel tab, string path)
    {
        if (tab.SavedContentHash is not string baseline)
        {
            return false;
        }
        try
        {
            using var cancel = new CancelToken();
            return string.Equals(
                _session.IndexedContentHashes([path], cancel)[0], baseline, StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>The deferred Ctrl+Shift+J landing. Detaches on the
    /// first publish either way: an answer about a different note is
    /// not an answer, and re-parking it would leave a request armed
    /// against a question nobody asked.
    ///
    /// Plan 47 CB-46 (#1988): except a publish inside a workspace action.
    /// One can only be dispatched there by a frame the action pumps, the
    /// unsaved-changes prompt above all, which is a message box: the
    /// window's admission sees no modal surface behind it, so the sheet
    /// opened and spoke inside the box, and when the reader chose No or
    /// Yes the open then put the next note under it. The press stays
    /// armed instead, and the action's end answers or drops it
    /// (<see cref="DropParkedSummaryIfNoteChanged"/>).</summary>
    private void OpenSummaryWhenPublished(object? sender, EventArgs eventArgs)
    {
        if (_persistenceBatchDepth > 0)
        {
            return;
        }
        AnswerParkedSummary(eventArgs as CitationsPanelViewModel.RowsPublishedEventArgs);
    }

    /// <summary>Answer the parked press: open the summary when the leaf is
    /// still on the note it asked about. When <paramref name="published"/>
    /// is the publish that answers it and the sheet opened, the sheet's
    /// sentence carries the leaf's count, and the leaf leaves its own out
    /// (plan 47 CB-46, #1955 comment 6958267786). Read after the open, so a
    /// refused admission keeps the count.</summary>
    private void AnswerParkedSummary(CitationsPanelViewModel.RowsPublishedEventArgs? published)
    {
        OpenSummaryWhenPublishedInvokedForTests++;
        Citations.RowsPublished -= OpenSummaryWhenPublished;
        _summaryParked = false;
        string? asked = _parkedSummaryPath;
        _parkedSummaryPath = null;
        _parkedSummaryTab = null;
        if (string.Equals(Citations.Path, asked, StringComparison.Ordinal))
        {
            CitationSummaryViewModel? before = CitationSummary;
            OpenCitationSummary();
            if (published is not null
                && CitationSummary is { } opened
                && !ReferenceEquals(opened, before))
            {
                published.CountSaidBySheet = true;
            }
        }
    }

    internal void ReloadBibliography()
    {
        if (_reloadInFlight)
        {
            return;
        }
        _reloadInFlight = true;

        void Apply(BibliographySeedOutcome outcome)
        {
            // Complete() is first-settle-wins, so on a retry the
            // ORIGINAL outcome is what the gate holds. The leaves need
            // the new one, which is what OverrideSeedOutcome carries.
            _bibliographySeed.Complete(outcome);
            Bibliography.ApplySeedOutcome(outcome);
            Bibliography.OverrideSeedOutcome(outcome);
            Citations.OverrideSeedOutcome(outcome);
            Bibliography.ForceReload();
            Citations.Refresh();
            _reloadInFlight = false;
        }

        if (!_startInteractionBackgroundWork)
        {
            Apply(ReadAndSeedSources());
            return;
        }
        // OFF the dispatcher. ReadAndSeedSources parses every .bib
        // source and rewrites the whole bibliography table under core's
        // connection mutex — core sizes that at "<10k entries
        // typically". Run inline from a menu command it froze the
        // window for the duration, which also freezes UIA, so the
        // screen reader goes silent too. Every other call of this in
        // the suite is deliberately scheduled; this one was not.
        SynchronizationContext? uiContext = SynchronizationContext.Current;
        _seedWork = Task.Run(() =>
        {
            BibliographySeedOutcome outcome = ReadAndSeedSources();
            if (uiContext is null)
            {
                Apply(outcome);
            }
            else
            {
                uiContext.Post(_ => Apply(outcome), null);
            }
        });
    }

    /// <summary>
    /// The ONE post-save funnel every note-scoped surface hangs off.
    ///
    /// There were ten call sites, all of them refreshing the link and
    /// task panels directly, and adding a surface meant remembering all
    /// ten. Citations was added and not remembered — so a save never
    /// updated it. Routing them through here means the next surface is
    /// wired once, not ten times.
    /// </summary>
    private void NotePersisted(string path)
    {
        // Plan 47 CB-46 (#1989): a save reloads the outline, the tasks, the
        // citations and the history list. When the shown tab is owed the
        // side leaves' follow for the note (_leafFollowsOwed), the follow
        // runs in their place, so the links and the embeds read it too.
        WorkspaceTabViewModel? owed = null;
        foreach ((WorkspaceTabViewModel tab, string stored) in _leafFollowsOwed.ToArray())
        {
            if (string.Equals(stored, path, StringComparison.Ordinal)
                && _leafFollowsOwed.Remove(tab)
                && ReferenceEquals(tab, ActiveGroup.ActiveTab)
                && string.Equals(tab.Path, path, StringComparison.Ordinal))
            {
                owed = tab;
            }
        }
        if (owed is not null)
        {
            FollowReseatInTheLeaves(owed, path, path);
            return;
        }
        Panels.NoteSaved(path);
        Citations.NoteSaved(path);
        // W4-7: a save appended a version row (HR-2: the list refreshes
        // on saves, not on op-log appends).
        History.NoteSaved(path);
    }

    /// <summary>Plan 47 CB-46 (#1989): the note at <paramref name="path"/>
    /// left the disk. The note-scoped surfaces keep what they show until a
    /// follow, a note change or a save loads the note again, so each one
    /// that shows rows retires the reads it already has out for the note:
    /// a read that met the missing note would publish its list empty. A
    /// Ctrl+Shift+J parked on the citations leaf's retired read is answered
    /// from the rows the leaf keeps, as a press on a leaf that is not
    /// loading is, on every route that finds the note gone: the
    /// invalidation, a rescan's silent reconciliation and a reopen. Inside
    /// a workspace action the action's end answers it
    /// (<see cref="DropParkedSummaryIfNoteChanged"/>), so nothing stays
    /// armed for a later sync to open. The Connections leaf is left
    /// to its delete route: a save never reloads it, and its loads follow
    /// the vault's change events.</summary>
    private void NoteLeftDisk(string path)
    {
        Panels.NoteLeftDisk(path);
        Citations.NoteLeftDisk(path);
        History.NoteLeftDisk(path);
        if (_summaryParked
            && _persistenceBatchDepth == 0
            && !Citations.IsLoading
            && string.Equals(Citations.Path, path, StringComparison.Ordinal))
        {
            AnswerParkedSummary(published: null);
        }
    }

    /// <summary>Bibliography row action: which notes cite this key.</summary>
    private FilesCitingViewModel? _pendingFilesCiting;

    /// <summary>
    /// Show the sheet only once the lookup has LANDED, as mac does
    /// (`isPresented: { filesCitingResult != nil }`, MainSplitView).
    ///
    /// A dialog's name is read on appear and never re-read, so showing
    /// the sheet first and loading after meant the count was never
    /// spoken: the name said "Files citing this entry" with no number,
    /// and the corrected name arrived with nobody listening. mac has no
    /// loading state here at all for exactly this reason.
    /// </summary>
    internal void OpenFilesCiting(string key, object? returnFocusToken = null)
    {
        _pendingFilesCiting?.Shutdown();
        _pendingFilesCiting = null;
        FilesCiting?.Shutdown();
        FilesCiting = null;
        // Derived from the workspace's own mode, not passed in. As a
        // parameter every caller had to remember it, and a test-mode
        // workspace that forgot got a sheet whose worker mutated an
        // ObservableCollection off-thread while the test read it.
        var sheet = new FilesCitingViewModel(
            _session, key, returnFocusToken,
            synchronousForTests: !_startInteractionBackgroundWork);
        _pendingFilesCiting = sheet;
        sheet.Loaded += OnFilesCitingLoaded;
        sheet.InterleaveForTests = FilesCitingInterleaveForTests;
        sheet.Load();
    }

    /// <summary>WB-4 test seam: copied onto each Files Citing sheet before
    /// its lookup starts (the sheet is unreachable until then), so a fact
    /// holds the lookup between its read and its publish. The sheet keeps
    /// its copy; clearing this one affects only later sheets.</summary>
    internal Action? FilesCitingInterleaveForTests { get; set; }

    /// <summary>Present the settled sheet, unless a later invocation
    /// has already superseded this one.</summary>
    private void OnFilesCitingLoaded(object? sender, EventArgs eventArgs)
    {
        if (sender is not FilesCitingViewModel sheet)
        {
            return;
        }
        sheet.Loaded -= OnFilesCitingLoaded;
        if (!ReferenceEquals(_pendingFilesCiting, sheet))
        {
            return;
        }
        _pendingFilesCiting = null;
        FilesCiting = sheet;
    }

    /// <summary>Bibliography row action: insert-citation is not
    /// buildable — core exports no citation mutator — so the product
    /// answer IS the announcement, exactly as on mac. The menu item
    /// stays ENABLED so the reason is discoverable rather than a
    /// greyed-out mystery.</summary>
    internal void AnnounceInsertCitationUnavailable() =>
        _announce(new A11yEvent.CitationInsertUnavailable());

    /// <summary>Ctrl+J (mac ⌘J): reveal the bibliography leaf and land
    /// on the expanded citation's key. Announces which of the two
    /// outcomes happened — the suite's ONLY host-composed texts
    /// (A5/A6).</summary>
    internal void JumpToBibliography()
    {
        if (CitationDetails is not { } details || details.EntryKey is not { Length: > 0 } key)
        {
            return;
        }

        // Mirror mac (AppState.swift:12307-12322), which does all of
        // this before announcing. Skipping any of it produced a
        // CONFIDENT LIE: the announcement said "Jumped to bibliography
        // entry" while focus never moved, because the leaf was hidden,
        // or showing the other segment, or filtered so the target was
        // not in the bound rows FocusRow scans.
        IsRightPaneVisible = true;
        Bibliography.Segment = BibliographySegment.Entries;
        // mac sets the search box to the key. That is not cosmetic: it
        // guarantees the target survives the filter, so the row the
        // announcement promises is the row that can be focused.
        Bibliography.SearchText = key;
        // mac clears expandedCitation. The sheet is IsDialog and
        // focus-trapped, so leaving it open would strand the user
        // typing into a grid behind a modal that still claims focus.
        details.SuppressFocusReturn();
        CitationDetails = null;

        ActiveLeaf = Leaves.First(
            leaf => string.Equals(leaf.Id, "bibliography", StringComparison.Ordinal));
        // W6-2 PR B (rule C, Term 3(a)): the reveal above is consumed with
        // the bibliography active — no Connections load.
        ConsumePendingMount();
        // The outcome depends on entries that may still be loading, so
        // the leaf decides it — immediately when they are already
        // published, at publish time otherwise.
        Bibliography.RequestKeyFocus(
            key,
            // W0.5-3 residue: bibliography-jump message builder, the
            // 1:1 twin of the mac AppState site.
            (jumpedKey, present) => _announce(new A11yEvent.HostComposed(
                present
                    ? CitationPhrase.JumpedToEntry(jumpedKey)
                    : CitationPhrase.SearchingBibliographyFor(jumpedKey),
                A11yPriority.Medium)));
    }
}
