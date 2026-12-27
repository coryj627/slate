// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-38c (#1665, CD27, rule A): an open editor popover the keys are in
/// survives a change the reader did not make with the keys there, and the keys
/// stay on the element they were on. Each fact opens the shipped window on a
/// fixture vault through the lifecycle's real open (its file-change listener
/// and change feed live), raises the real Ctrl+E or Ctrl+Enter on the editor's
/// text area, activates the window through its own messages, and drives one
/// route of the spec's routes table. No fact needs the desktop's foreground or
/// hands the keys to another window. The watcher's sentence is held while the
/// popover holds the keys (the lifecycle's modal read), as under every sheet.
/// What a card shows afterwards is the owner's answer to Call 1, "Refresh where
/// the keys are not": it follows its target silently where the keys are not,
/// waits while they are inside it, and a target that is gone shows core's
/// unavailable text with Open source kept, whose press opens nothing.
/// </summary>
public sealed class EditorPopoverOutsideChangeTests
{
    private const string SourceText =
        "# Source\n\nPlain prose here.\n\n![[target#Destination]]\n\nA citation [@doe] here.\n\n- [ ] a task\n";

    private const string TargetText = "# Lead\n\n## Destination\n\nSection body.\n";

    private const string NestingTargetText = "# Lead\n\n## Destination\n\nSection body.\n\n![[inner]]\n";

    private const string InnerText = "# Inner\n\nInner body.\n";

    private const string OtherText = "# Other\n\nUnrelated.\n";

    private const string ImageSourceText = "# Images\n\nA picture:\n\n![[pic.png]]\n";

    private const string TheCard = "Embed preview for target. Embedded section: Destination from target.md.";

    private const string TheGoneTarget = "Embed preview for target. Target not found: target#Destination.";

    private const string TheGoneInnerTarget = "Embed preview for inner. Target not found: inner.";

    // ---- F1, F2, F3: the runs ------------------------------------------------------

    /// <summary>F1 (AGENTS.md's republish fact): a Watcher run after another
    /// program wrote a note leaves the popover open and the keys on the element
    /// they were on, wherever in the popover that is, and its sentence is
    /// held.</summary>
    [Theory]
    [InlineData("close")]
    [InlineData("open-source")]
    [InlineData("body")]
    [InlineData("card-text")]
    [InlineData("cite-close")]
    [InlineData("hover-focus")]
    public void AWatcherRunKeepsTheReadersElementAndFocus(string keys) => Run(bench =>
    {
        bench.OpenThePopover(keys);
        object held = bench.PlaceTheKeys(keys);
        string name = bench.Interactions.PopoverAutomationName;
        using var witness = new Witness(bench);

        bench.Write("other.md", OtherText + "\nChanged by another program.\n");
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        AssertKept(bench, witness, held);
        Assert.Contains(witness.ModalAnswers, answer => answer);
        Assert.Equal(name, bench.Interactions.PopoverAutomationName);
    });

    /// <summary>F2: every run reason keeps the popover; only a Watcher run's
    /// sentence passes the modal gate, so a Refresh's sentence and a
    /// Foreground run's sentence for a change it found are still said.</summary>
    [Theory]
    [InlineData("watcher-none", null)]
    [InlineData("foreground-none", null)]
    [InlineData("foreground-change", "Files refreshed. 1 new or changed, 0 removed.")]
    [InlineData("explicit-none", "Files refreshed. No changes.")]
    [InlineData("explicit-change", "Files refreshed. 1 new or changed, 0 removed.")]
    public void EveryRunReasonKeepsThePopover(string route, string? said) => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        if (route.StartsWith("foreground", StringComparison.Ordinal))
        {
            // Past the open scan's cooldown, so the run is not skipped; the
            // lifecycle's scan clock has no seam this bench can reach.
            bench.PumpFor(TimeSpan.FromMilliseconds(5200));
        }

        using var witness = new Witness(bench);
        if (route.EndsWith("change", StringComparison.Ordinal))
        {
            bench.Write("other.md", OtherText + "\nChanged by another program.\n");
        }

        bench.Rescan(route switch
        {
            "watcher-none" => RescanReason.Watcher,
            "foreground-none" or "foreground-change" => RescanReason.Foreground,
            _ => RescanReason.Explicit,
        });
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the popover closed ({witness})");
        Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.Equal(0, witness.FocusChanges);
        if (said is null)
        {
            Assert.DoesNotContain(witness.Posts, IsTheWatchersSentence);
        }
        else
        {
            Assert.Contains(said, witness.Posts);
        }
    });

    /// <summary>F3: a watcher request queued while the window was away runs on
    /// the return; the popover stays, the keys come back to Close (the one
    /// focus change, the restore), the modal read answers that the popover is
    /// open, and the sentence is held.</summary>
    [Theory]
    [InlineData("close")]
    [InlineData("cite-close")]
    public void AWatcherRequestQueuedWhileAwayKeepsThePopover(string keys) => Run(bench =>
    {
        bench.OpenThePopover(keys);
        object held = bench.PlaceTheKeys(keys);
        using var witness = new Witness(bench);

        bool ran = bench.AwayAndBack(() =>
        {
            bench.Write("other.md", OtherText + "\nChanged by another program.\n");
            _ = bench.Lifecycle.RescanAsync(RescanReason.Watcher);
        });
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        Assert.True(ran, $"premise: no run on the return ({witness})");
        AssertKept(bench, witness, held, focusChanges: 1);
        Assert.Contains(witness.ModalAnswers, answer => answer);
    });

    // ---- F4: the reload ------------------------------------------------------------

    /// <summary>F4: another program wrote the note itself, and the run reloads
    /// its clean tab, replacing the tab's coordinator. The popover is carried
    /// into the new coordinator before the host sees it: the layer is never
    /// hidden, the host's session is the new one, the old one is disposed, the
    /// keys stay on their element, and the sentence is held. Under the palette
    /// the carried popover keeps its keys flag, so the same run's resync does not
    /// close it, and the palette's Escape gives the keys back to Close.</summary>
    [Theory]
    [InlineData("close")]
    [InlineData("open-source")]
    [InlineData("body")]
    [InlineData("cite-close")]
    [InlineData("palette")]
    public void AReloadCarriesThePopoverIntoTheNewSession(string keys) => Run(bench =>
    {
        bool palette = keys == "palette";
        bench.OpenThePopover(palette ? "close" : keys);
        object held = bench.PlaceTheKeys(palette ? "close" : keys);
        EditorInteractionCoordinator before = bench.Interactions;
        string name = before.PopoverAutomationName;
        if (palette)
        {
            bench.OpenThePalette();
        }

        using var witness = new Witness(bench);
        bench.Write("source.md", SourceText + "\nA line another program added.\n");
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        EditorInteractionCoordinator after = bench.Interactions;
        Assert.NotSame(before, after);
        Assert.True(before.IsDisposed, "premise: the replaced coordinator was not disposed");
        Assert.True(after.IsPopoverOpen, $"the reload did not carry the popover ({witness})");
        Assert.True(bench.HostSessionIsTheTabs(), "the popover's host does not hold the tab's new session");
        Assert.Equal(0, witness.LayerHides);
        Assert.Equal(name, after.PopoverAutomationName);
        // D5: the carry presents again with nothing said, and the held
        // watcher sentence is the only line the run had to say.
        Assert.Empty(witness.Posts);
        // D14, E9: the menu stays off across the reload (CB-38b), not even on
        // for a moment while the reload notifies its item. The menu is the
        // window's own field, so the witness always watches it.
        Assert.True(witness.MenuTurnedOn == 0, $"the menu turned on during the reload ({witness})");
        Assert.False(bench.MainMenu.IsEnabled, $"the menu is on after the reload ({witness})");
        if (palette)
        {
            Assert.True(bench.Lifecycle.Palette.IsOpen, "premise: the palette closed");
            bench.CloseThePalette();
            Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the palette's Escape left the keys on {bench.Where} ({witness})");
            Assert.True(bench.Interactions.IsPopoverOpen, $"the popover closed under the palette ({witness})");
            return;
        }

        Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.Equal(0, witness.FocusChanges);
    });

    // ---- F5, F5b, F5c: renames, deletions and re-seats -----------------------------

    /// <summary>F5: another program renames or deletes the note or what it
    /// embeds; the run marks the paths missing and resyncs; the popover stays
    /// and the keys stay.</summary>
    [Theory]
    [InlineData("rename-source")]
    [InlineData("delete-source")]
    [InlineData("rename-target")]
    [InlineData("delete-target")]
    public void ARenameOrDeleteKeepsThePopover(string route) => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        using var witness = new Witness(bench);

        string file = route.EndsWith("source", StringComparison.Ordinal) ? "source.md" : "target.md";
        if (route.StartsWith("rename", StringComparison.Ordinal))
        {
            File.Move(bench.PathOf(file), bench.PathOf("moved-" + file));
        }
        else
        {
            File.Delete(bench.PathOf(file));
        }

        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        AssertKept(bench, witness, held);
        if (file == "source.md")
        {
            Assert.True(bench.Tab.IsMissingFromDisk, "premise: the tab is not marked missing");
        }
    });

    /// <summary>F5b: the note deleted with the popover kept, then written back:
    /// the next run re-seats the missing tab in place, and the popover is
    /// carried into its new coordinator.</summary>
    [Fact]
    public void AMissingNoteBackOnDiskCarriesThePopover() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        using var witness = new Witness(bench);

        File.Delete(bench.PathOf("source.md"));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the deletion closed the popover ({witness})");
        Assert.True(bench.Tab.IsMissingFromDisk, "premise: the tab is not marked missing");
        EditorInteractionCoordinator before = bench.Interactions;

        bench.Write("source.md", SourceText);
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        Assert.False(bench.Tab.IsMissingFromDisk, "premise: the run did not re-seat the tab");
        Assert.NotSame(before, bench.Interactions);
        Assert.Equal(0, witness.LayerHides);
        AssertKept(bench, witness, held);
        Assert.Empty(witness.Posts);
    });

    /// <summary>F5c: a Slate-owned Created or Renamed brings the deleted note
    /// back, and the funnel re-seats the missing tab in place
    /// (ReseatMissingTabs); the popover is carried into its new
    /// coordinator.</summary>
    [Fact]
    public void ASlateOwnedReseatCarriesThePopover() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        using var witness = new Witness(bench);

        File.Delete(bench.PathOf("source.md"));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the deletion closed the popover ({witness})");
        EditorInteractionCoordinator before = bench.Interactions;

        bench.Write("source.md", SourceText);
        bench.Workspace.ReseatMissingTabs();
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        Assert.False(bench.Tab.IsMissingFromDisk, "premise: the funnel's re-seat did not re-seat the tab");
        Assert.NotSame(before, bench.Interactions);
        Assert.Equal(0, witness.LayerHides);
        AssertKept(bench, witness, held);
        Assert.Empty(witness.Posts);
    });

    // ---- F6, F7, F9, F9b, F13, F14: the other outside routes ----------------------

    /// <summary>F6: the note's text replaced under the editor while the keys
    /// are in the popover, so no change to its document is the reader's own:
    /// another writer's bytes adopted, a same-path peer's adopt or edit
    /// mirrored, a task toggle's splice.</summary>
    [Theory]
    [InlineData("adopt-source")]
    [InlineData("peer-adopt")]
    [InlineData("peer-edit")]
    [InlineData("task-toggle")]
    public void ATextReplacementKeepsThePopover(string route) => Run(
        bench =>
        {
            bench.OpenThePopover("close");
            object held = bench.PlaceTheKeys("close");
            using var witness = new Witness(bench);

            switch (route)
            {
                case "adopt-source":
                    bench.Write("source.md", SourceText + "\nA line another writer added.\n");
                    Assert.True(bench.Tab.RebaselineToRead(bench.Session.ReadTextIdentified("source.md")), "premise: the tab did not adopt the bytes");
                    break;
                case "peer-adopt":
                    bench.Write("source.md", SourceText + "\nA line another writer added.\n");
                    Assert.True(bench.Peer!.RebaselineToRead(bench.Session.ReadTextIdentified("source.md")), "premise: the peer did not adopt the bytes");
                    break;
                case "peer-edit":
                    bench.Peer!.Text += "x";
                    Assert.True(bench.Tab.IsDirty, "premise: the peer's edit was not mirrored");
                    break;
                default:
                    {
                        TaskItem task = bench.Session.TasksForFile("source.md")[0];
                        TabTaskToggle toggled = bench.Tab.ToggleTask(task, bench.Announcer.Post);
                        Assert.False(toggled is TabTaskToggle.Refused or TabTaskToggle.RefusedBusy, $"premise: the toggle was refused ({toggled})");
                        break;
                    }
            }

            Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
            AssertKept(bench, witness, held);
        },
        peer: route.StartsWith("peer", StringComparison.Ordinal));

    /// <summary>F7: another tab's save of the embedded note, the change feed
    /// of a Slate write.</summary>
    [Fact]
    public void TheChangeFeedOfASlateWriteKeepsThePopover() => Run(
        bench =>
        {
            bench.OpenThePopover("close");
            object held = bench.PlaceTheKeys("close");
            using var witness = new Witness(bench);

            WorkspaceTabViewModel target = bench.TargetTab!;
            target.Text = TargetText.Replace("Section body.", "Section body, saved by another tab.", StringComparison.Ordinal);
            Task<bool> save = target.SaveAsync(announce: true);
            PumpedDispatcher.PumpUntilDrained(save, TimeSpan.FromSeconds(20));
            Assert.True(save.Result, "premise: the other tab's save failed");
            Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

            AssertKept(bench, witness, held);
        },
        targetTab: true);

    /// <summary>F9: a Slate-owned rename of the note, the funnel's
    /// RetargetPath.</summary>
    [Fact]
    public void ASlateRenameOfTheNoteKeepsThePopover() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        using var witness = new Witness(bench);

        File.Move(bench.PathOf("source.md"), bench.PathOf("moved-source.md"));
        bench.Workspace.RetargetPath("source.md", "moved-source.md");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        Assert.Equal("moved-source.md", bench.Tab.Path);
        AssertKept(bench, witness, held);
    });

    /// <summary>F9b: an outside change while a surface (the palette) is open
    /// over the popover: the popover stays under it, and the palette's Escape
    /// gives the keys back to Close.</summary>
    [Fact]
    public void AnOutsideChangeUnderASurfaceKeepsThePopover() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        bench.OpenThePalette();
        using var witness = new Witness(bench);

        bench.Write("other.md", OtherText + "\nChanged by another program.\n");
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the popover closed under the palette ({witness})");

        bench.CloseThePalette();
        Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the palette's Escape left the keys on {bench.Where} ({witness})");
        Assert.DoesNotContain(witness.Posts, IsTheWatchersSentence);
    });

    /// <summary>F13: a property write's read-back failed; the tab is marked
    /// stale and its sentence is said, and the popover stays.</summary>
    [Fact]
    public void APropertyReadBackFailureKeepsThePopover() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        using var witness = new Witness(bench);

        bench.Tab.MarkPropertyStaleAfterAFailedReadBack(bench.Announcer.Post);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        AssertKept(bench, witness, held);
        Assert.Contains(
            "Properties changed on disk, but the editor no longer matches it. Save or reopen the note to reconcile.",
            witness.Posts);
    });

    /// <summary>F14: a task toggle landed on disk but was not spliced into
    /// this tab; the tab is marked stale and its sentence is said, and the
    /// popover stays.</summary>
    [Fact]
    public void AnUnsplicedTaskToggleKeepsThePopover() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        using var witness = new Witness(bench);

        bench.Tab.ReconcileAfterExternalTaskWrite("a hash this tab does not have", bench.Announcer.Post);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        AssertKept(bench, witness, held);
        Assert.Contains(
            "Task toggled on disk, but the editor no longer matches it. Reopen the note before editing.",
            witness.Posts);
    });

    // ---- F8: a preview still loading -----------------------------------------------

    /// <summary>F8: a preview still loading when the change lands is asked for
    /// again from the embed as the note has it now; it resolves, its sentence
    /// is said once, and the keys stay on Close, or, from the loading body,
    /// land on the card's first stop. A same-path peer's edit mirrored moves
    /// only the editor's text, not the note's saved bytes, and the request in
    /// flight is asked for again all the same (E1).</summary>
    [Theory]
    [InlineData("watcher", "loading-close")]
    [InlineData("watcher", "loading-body")]
    [InlineData("reload", "loading-close")]
    [InlineData("reload", "loading-body")]
    [InlineData("peer-edit", "loading-close")]
    [InlineData("peer-edit", "loading-body")]
    public void ALoadingPreviewIsAskedForAgain(string route, string keys) => Run(
        bench =>
        {
            bench.Parking = true;
            bench.OpenThePopover(keys);
            object held = bench.PlaceTheKeys(keys);
            using var witness = new Witness(bench);
            var mark = bench.Mark();

            if (route == "peer-edit")
            {
                bench.Peer!.Text += "x";
                Assert.True(bench.Tab.IsDirty, "premise: the peer's edit was not mirrored");
                bench.Settle();
            }
            else
            {
                if (route == "reload")
                {
                    bench.Write("source.md", SourceText + "\nA line another program added.\n");
                }

                bench.Rescan(RescanReason.Watcher);
            }

            Assert.True(bench.WaitForTheFollow(mark, andTheWorkers: false), $"premise: no follow ran ({witness})");
            Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the loading popover closed ({witness})");
            Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");

            bench.ReleaseTheResolves();
            Assert.True(
                bench.WaitFor(() => bench.Interactions.PopoverAutomationName == TheCard, 20000),
                $"the preview never resolved: '{bench.Interactions.PopoverTitle}' ({witness})");
            Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

            Assert.True(bench.Interactions.IsPopoverOpen, $"the resolved popover closed ({witness})");
            Assert.Equal(1, witness.Posts.Count(post => post == TheCard));
            Assert.DoesNotContain(witness.Posts, IsTheWatchersSentence);
            if (keys == "loading-close")
            {
                Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
            }
            else
            {
                Assert.True(
                    ReferenceEquals(Keyboard.FocusedElement, FirstStopIn(bench.Card())),
                    $"the keys are on {bench.Where}, not the card's first stop ({witness})");
            }
        },
        peer: route == "peer-edit");

    // ---- F10, F11, F12: the embed in the note as it is now -------------------------

    /// <summary>F10: another program renames the target and rewrites the link
    /// to it while the window is away. On the return the card follows the
    /// rewritten embed (the embed on its old line), names the new target, and
    /// Open source opens it.</summary>
    [Fact]
    public void TheEmbedFollowsALinkRewrite() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        using var witness = new Witness(bench);

        _ = bench.AwayAndBack(() =>
        {
            File.Move(bench.PathOf("target.md"), bench.PathOf("renamed.md"));
            bench.Write("source.md", SourceText.Replace("![[target#Destination]]", "![[renamed#Destination]]", StringComparison.Ordinal));
            _ = bench.Lifecycle.RescanAsync(RescanReason.Watcher);
        });

        Assert.True(
            bench.WaitFor(() => bench.Tab.EditorInteractions?.PopoverAutomationName == "Embed preview for renamed. Embedded section: Destination from renamed.md.", 10000),
            $"the card did not follow the rewritten embed: '{bench.Tab.EditorInteractions?.PopoverAutomationName}' ({witness})");
        AssertKept(bench, witness, held, focusChanges: 1);

        bench.Interactions.OpenPopoverSourceCommand.Execute(null);
        Assert.True(
            bench.WaitFor(() => bench.Workspace.ActiveGroup.ActiveTab?.Path == "renamed.md", 10000),
            $"Open source did not open the new target ({bench.Workspace.ActiveGroup.ActiveTab?.Path})");
    });

    /// <summary>F11: the note no longer embeds what the popover shows: the
    /// popover keeps what it shows and asks for nothing.</summary>
    [Fact]
    public void ARemovedEmbedKeepsWhatThePopoverShows() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
        using var witness = new Witness(bench);
        int resolves = bench.EmbedResolves;
        var mark = bench.Mark();

        bench.Write("source.md", SourceText.Replace("![[target#Destination]]\n\n", string.Empty, StringComparison.Ordinal));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheFollow(mark), $"premise: no follow ran ({witness})");

        AssertKept(bench, witness, held);
        Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
        Assert.Equal(resolves, bench.EmbedResolves);
    });

    /// <summary>F12: two lines inserted above the embed: the header names its
    /// new line, and the card the keys may be reading is the same object.</summary>
    [Fact]
    public void AMovedEmbedKeepsItsCardAndItsLine() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
        using var witness = new Witness(bench);

        bench.Write("source.md", SourceText.Replace("Plain prose here.\n", "Plain prose here.\n\nTwo lines another program added.\n\n", StringComparison.Ordinal));
        bench.Rescan(RescanReason.Watcher);

        Assert.True(
            bench.WaitFor(() => bench.Tab.EditorInteractions?.PopoverTitle.EndsWith("source line 8", StringComparison.Ordinal) == true, 10000),
            $"the header does not name the embed's new line: '{bench.Tab.EditorInteractions?.PopoverTitle}' ({witness})");
        AssertKept(bench, witness, held);
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
    });

    // ---- F15: rule A ---------------------------------------------------------------

    /// <summary>F15 (rule A): a popover the keys are not in still closes on an
    /// outside change, the keys stay where they are, and the sentence is
    /// said.</summary>
    [Theory]
    [InlineData("out")]
    [InlineData("hover-editor")]
    public void ThePopoverTheKeysAreNotInStillCloses(string keys) => Run(bench =>
    {
        bench.OpenThePopover(keys);
        object held = bench.PlaceTheKeys(keys);
        using var witness = new Witness(bench);

        bench.Write("other.md", OtherText + "\nChanged by another program.\n");
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        Assert.False(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the popover the keys are not in stayed open ({witness})");
        Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.Contains("Files refreshed. 1 new or changed, 0 removed.", witness.Posts);
    });

    // ---- F16: Call 1 (option B) and Call 8 -----------------------------------------

    /// <summary>F16: the shown section changed with the keys on Close: the card
    /// follows at once, the keys stay, and nothing is said.</summary>
    [Fact]
    public void TheCardFollowsItsTargetWhereTheKeysAreNot() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        using var witness = new Witness(bench);

        bench.Write("target.md", TargetText.Replace("Section body.", "Section body, changed by another program.", StringComparison.Ordinal));
        bench.Rescan(RescanReason.Watcher);

        Assert.True(
            bench.WaitFor(() => CardText(bench.Tab.EditorInteractions?.PopoverEmbedRoot).Contains("changed by another program", StringComparison.Ordinal), 10000),
            $"the card did not follow: '{CardText(bench.Tab.EditorInteractions?.PopoverEmbedRoot)}' ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        AssertKept(bench, witness, held);
        Assert.Empty(witness.Posts);
    });

    /// <summary>F16 and Call 8: the target deleted with the keys on Open source:
    /// the card turns to core's unavailable text, Open source stays shown with
    /// the keys on it, and nothing is said; its press then says the unavailable
    /// sentence and opens nothing.</summary>
    [Fact]
    public void AVanishedTargetKeepsOpenSourceAndItsPressAnswers() => Run(bench =>
    {
        bench.OpenThePopover("open-source");
        object held = bench.PlaceTheKeys("open-source");
        using var witness = new Witness(bench);

        File.Delete(bench.PathOf("target.md"));
        bench.Rescan(RescanReason.Watcher);

        Assert.True(
            bench.WaitFor(() => bench.Tab.EditorInteractions?.PopoverAutomationName == TheGoneTarget, 10000),
            $"the card did not turn unavailable: '{bench.Tab.EditorInteractions?.PopoverAutomationName}' ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        AssertKept(bench, witness, held);
        Assert.True(bench.Interactions.CanOpenPopoverSource, "Open source went off under the keys");
        Assert.Empty(witness.Posts);

        var press = bench.Mark();
        bench.Interactions.OpenPopoverSourceCommand.Execute(null);
        Assert.True(bench.WaitForTheCheck(press), $"premise: the press was not answered ({witness})");

        Assert.Equal("source.md", bench.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);
        Assert.True(bench.Interactions.IsPopoverOpen, "the press closed the popover");
        Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
    });

    /// <summary>Call 8: Open source pressed on a target that has gone before any
    /// run saw it: it opens nothing, the card turns to core's unavailable text
    /// with Open source still shown, and that sentence is said.</summary>
    [Fact]
    public void AnOpenSourcePressOnAGoneTargetOpensNothing() => Run(bench =>
    {
        bench.OpenThePopover("open-source");
        object held = bench.PlaceTheKeys("open-source");
        using var witness = new Witness(bench);

        File.Delete(bench.PathOf("target.md"));
        var press = bench.Mark();
        bench.Interactions.OpenPopoverSourceCommand.Execute(null);
        Assert.True(bench.WaitForTheCheck(press), $"premise: the press was not answered ({witness})");

        Assert.Equal("source.md", bench.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.False(bench.Workspace.ActiveGroup.ActiveTab?.IsMissingFromDisk == true, "the press opened the missing note");
        Assert.True(bench.Interactions.IsPopoverOpen, $"the press closed the popover ({witness})");
        Assert.Equal(TheGoneTarget, bench.Interactions.PopoverAutomationName);
        Assert.True(bench.Interactions.CanOpenPopoverSource, "Open source went off under the keys");
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);
        Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
    });

    /// <summary>Call 8, as ruled: a nested card's Jump to source on a target
    /// that has gone opens nothing and says the unavailable sentence for the
    /// nested target, and the card is unchanged.</summary>
    [Fact]
    public void ANestedJumpToSourceOnAGoneTargetSaysItsSentence() => Run(
        bench =>
        {
            bench.OpenThePopover("close");
            _ = bench.PlaceTheKeys("close");
            EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
            Expander nested = ShownShell.Descendants(bench.Card()).OfType<Expander>().Skip(1).First();
            nested.IsExpanded = true;
            bench.Settle();
            Button jump = ShownShell.Descendants(nested).OfType<Button>()
                .First(button => AutomationProperties.GetName(button) == "Jump to source: inner.md");
            Assert.True(jump.Focus(), "premise: the nested Jump to source refused the keys");
            bench.Settle();
            using var witness = new Witness(bench);

            File.Delete(bench.PathOf("inner.md"));
            var press = bench.Mark();
            jump.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, jump));
            Assert.True(bench.WaitForTheCheck(press), $"premise: the press was not answered ({witness})");

            Assert.Equal("source.md", bench.Workspace.ActiveGroup.ActiveTab?.Path);
            Assert.True(bench.Interactions.IsPopoverOpen, $"the press closed the popover ({witness})");
            Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
            Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
            Assert.Equal(new[] { TheGoneInnerTarget }, witness.Posts);
            Assert.True(ReferenceEquals(jump, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        },
        targetText: NestingTargetText);

    /// <summary>F16: a run that changed nothing the card shows does not rebuild
    /// it: the same card and the same elements under the keys.</summary>
    [Fact]
    public void AnUnchangedCardIsNotRebuilt() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
        TextBox box = bench.CardText();
        using var witness = new Witness(bench);
        var mark = bench.Mark();

        bench.Write("other.md", OtherText + "\nChanged by another program.\n");
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");

        AssertKept(bench, witness, held);
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
        Assert.Same(box, bench.CardText());
    });

    /// <summary>F16: a rebuilt card keeps the reader's expansion at the same
    /// place.</summary>
    [Fact]
    public void ARefreshKeepsTheReadersExpansion() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        Expander card = ShownShell.Descendants(bench.Card()).OfType<Expander>().First();
        card.IsExpanded = false;
        bench.Settle();
        using var witness = new Witness(bench);

        bench.Write("target.md", TargetText.Replace("Section body.", "Section body, changed by another program.", StringComparison.Ordinal));
        bench.Rescan(RescanReason.Watcher);

        Assert.True(
            bench.WaitFor(() => CardText(bench.Tab.EditorInteractions?.PopoverEmbedRoot).Contains("changed by another program", StringComparison.Ordinal), 10000),
            $"premise: the card did not follow ({witness})");
        bench.Settle();
        Expander after = ShownShell.Descendants(bench.Card()).OfType<Expander>().First();
        Assert.NotSame(card, after);
        Assert.False(after.IsExpanded, "the rebuilt card lost the reader's collapse");
        AssertKept(bench, witness, held);
    });

    /// <summary>F16: an embedded picture changed by another program is shown
    /// changed, by its pixels.</summary>
    [Fact]
    public void AChangedPictureIsRefreshed() => Run(
        bench =>
        {
            bench.OpenThePopover("close");
            object held = bench.PlaceTheKeys("close");
            string before = PictureOf(bench.Interactions);
            using var witness = new Witness(bench);

            bench.WritePicture(Colors.SteelBlue);
            bench.Rescan(RescanReason.Watcher);

            Assert.True(
                bench.WaitFor(() => bench.Tab.EditorInteractions is { } now && PictureOf(now) != before, 10000),
                $"the picture did not follow ({witness})");
            AssertKept(bench, witness, held);
        },
        note: "img-source.md");

    // ---- The class rule: a refresh or a press never collapses or rebuilds what -------
    // ---- holds the keys. One fact per place the keys can rest when one lands. --------

    private const string ChangedSection = "changed by another program";

    private static string ChangedTarget(string targetText) =>
        targetText.Replace("Section body.", "Section body, " + ChangedSection + ".", StringComparison.Ordinal);

    /// <summary>Another program changes the shown section or deletes the target,
    /// and a Watcher run lands.</summary>
    private static void TheTargetChanges(Bench bench, string change, string targetText)
    {
        if (change == "deleted")
        {
            File.Delete(bench.PathOf("target.md"));
        }
        else
        {
            bench.Write("target.md", ChangedTarget(targetText));
        }

        bench.Rescan(RescanReason.Watcher);
    }

    private static bool TheChangeIsShown(Bench bench, string change) =>
        bench.Tab.EditorInteractions is { } now
        && (change == "deleted"
            ? now.PopoverAutomationName == TheGoneTarget && now.CanOpenPopoverSource
            : CardText(now.PopoverEmbedRoot).Contains(ChangedSection, StringComparison.Ordinal));

    /// <summary>A place outside the popover's content (Close, Open source): the
    /// refresh lands at once, nothing moves, nothing is said.</summary>
    private static void ARefreshLandsAroundTheKeysOn(Bench bench, UIElement place, string change, string targetText)
    {
        Assert.True(place.Focus(), "premise: the place refused the keys");
        bench.Settle();
        using var witness = new Witness(bench);
        var mark = bench.Mark();

        TheTargetChanges(bench, change, targetText);
        Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");
        Assert.True(bench.WaitFor(() => TheChangeIsShown(bench, change), 10000), $"the refresh did not land ({witness})");

        AssertKept(bench, witness, place);
        Assert.True(place.IsVisible, "the element that holds the keys was collapsed");
        Assert.Empty(witness.Posts);
    }

    /// <summary>A place inside the popover's content: the refresh waits while
    /// the keys are there (nothing collapsed or rebuilt, nothing said), and lands
    /// once they leave for Close.</summary>
    private static void ARefreshWaitsWhileTheKeysAreOn(Bench bench, UIElement place, string change, string targetText)
    {
        Assert.True(place.Focus(), "premise: the place refused the keys");
        bench.Settle();
        Assert.True(ReferenceEquals(place, Keyboard.FocusedElement) && bench.KeysInPopover, $"premise: the keys are on {bench.Where}");
        EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
        string name = bench.Interactions.PopoverAutomationName;
        using var witness = new Witness(bench);
        var mark = bench.Mark();

        TheTargetChanges(bench, change, targetText);
        Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");

        AssertKept(bench, witness, place);
        Assert.True(place.IsVisible, $"the element that holds the keys was collapsed ({witness})");
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
        Assert.Equal(name, bench.Interactions.PopoverAutomationName);
        Assert.True(bench.Interactions.RefreshWaitsForTheKeysForTests, "the refresh is not waiting for the keys");
        Assert.Empty(witness.Posts);

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(bench.WaitFor(() => TheChangeIsShown(bench, change), 10000), $"the refresh did not land once the keys left ({witness})");
        Assert.True(ReferenceEquals(bench.Close, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.Empty(witness.Posts);
    }

    private static Button JumpToSource(DependencyObject within, string target) =>
        ShownShell.Descendants(within).OfType<Button>().First(button => AutomationProperties.GetName(button) == "Jump to source: " + target);

    private static Expander TheNestedCard(Bench bench)
    {
        Expander nested = ShownShell.Descendants(bench.Card()).OfType<Expander>().Skip(1).First();
        nested.IsExpanded = true;
        bench.Settle();
        return nested;
    }

    /// <summary>Place: the popover's Close button.</summary>
    [Theory]
    [InlineData("changed")]
    [InlineData("deleted")]
    public void ARefreshKeepsTheKeysOnClose(string change) => Run(bench =>
    {
        bench.OpenThePopover("close");
        ARefreshLandsAroundTheKeysOn(bench, bench.Close!, change, TargetText);
    });

    /// <summary>Place: the popover's Open source button, kept shown when the
    /// target goes.</summary>
    [Theory]
    [InlineData("changed")]
    [InlineData("deleted")]
    public void ARefreshKeepsTheKeysOnOpenSource(string change) => Run(bench =>
    {
        bench.OpenThePopover("close");
        ARefreshLandsAroundTheKeysOn(bench, bench.OpenSource!, change, TargetText);
    });

    /// <summary>Place: the card's own view, a Tab stop of its own (find 1).</summary>
    [Theory]
    [InlineData("changed")]
    [InlineData("deleted")]
    public void ARefreshWaitsWhileTheKeysAreOnTheCardsOwnView(string change) => Run(bench =>
    {
        bench.OpenThePopover("close");
        ARefreshWaitsWhileTheKeysAreOn(bench, bench.Card(), change, TargetText);
    });

    /// <summary>Place: the card's header (its expander's toggle).</summary>
    [Theory]
    [InlineData("changed")]
    [InlineData("deleted")]
    public void ARefreshWaitsWhileTheKeysAreOnTheCardsHeader(string change) => Run(bench =>
    {
        bench.OpenThePopover("close");
        UIElement header = FirstStopIn(bench.Card()) ?? throw new Xunit.Sdk.XunitException("premise: the card has no stop");
        ARefreshWaitsWhileTheKeysAreOn(bench, header, change, TargetText);
    });

    /// <summary>Place: the card's content box.</summary>
    [Theory]
    [InlineData("changed")]
    [InlineData("deleted")]
    public void ARefreshWaitsWhileTheKeysAreInTheCardsContentBox(string change) => Run(bench =>
    {
        bench.OpenThePopover("close");
        ARefreshWaitsWhileTheKeysAreOn(bench, bench.CardText(), change, TargetText);
    });

    /// <summary>Place: the card's own Jump to source. A refresh waits; and a
    /// press on a target that has gone (D4) says the unavailable sentence and
    /// keeps the card while the keys are on the button, turning it unavailable
    /// once they leave, with nothing more said.</summary>
    [Theory]
    [InlineData("changed")]
    [InlineData("deleted")]
    [InlineData("pressed")]
    public void ARefreshOrAPressWaitsWhileTheKeysAreOnTheCardsJumpToSource(string change) => Run(bench =>
    {
        bench.OpenThePopover("close");
        Button jump = JumpToSource(bench.Card(), "target.md");
        if (change != "pressed")
        {
            ARefreshWaitsWhileTheKeysAreOn(bench, jump, change, TargetText);
            return;
        }

        Assert.True(jump.Focus(), "premise: the card's Jump to source refused the keys");
        bench.Settle();
        EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
        using var witness = new Witness(bench);
        var mark = bench.Mark();

        File.Delete(bench.PathOf("target.md"));
        jump.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, jump));
        Assert.True(bench.WaitForTheCheck(mark), $"premise: the press was not answered ({witness})");

        Assert.Equal("source.md", bench.Workspace.ActiveGroup.ActiveTab?.Path);
        AssertKept(bench, witness, jump);
        Assert.True(jump.IsVisible, $"the button that holds the keys was collapsed ({witness})");
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(bench.WaitFor(() => TheChangeIsShown(bench, "deleted"), 10000), $"the card did not turn unavailable once the keys left ({witness})");
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);
    });

    /// <summary>Place: a nested card's header.</summary>
    [Theory]
    [InlineData("changed")]
    [InlineData("deleted")]
    public void ARefreshWaitsWhileTheKeysAreOnANestedCardsHeader(string change) => Run(
        bench =>
        {
            bench.OpenThePopover("close");
            UIElement header = FirstStopIn(TheNestedCard(bench)) ?? throw new Xunit.Sdk.XunitException("premise: the nested card has no stop");
            ARefreshWaitsWhileTheKeysAreOn(bench, header, change, NestingTargetText);
        },
        targetText: NestingTargetText);

    /// <summary>Place: a nested card's content box.</summary>
    [Theory]
    [InlineData("changed")]
    [InlineData("deleted")]
    public void ARefreshWaitsWhileTheKeysAreInANestedCardsContentBox(string change) => Run(
        bench =>
        {
            Expander nested = TheNestedCardOpened(bench);
            TextBox box = ShownShell.Descendants(nested).OfType<TextBox>()
                .First(candidate => candidate.IsVisible && AutomationProperties.GetName(candidate) == "Embedded content");
            ARefreshWaitsWhileTheKeysAreOn(bench, box, change, NestingTargetText);
        },
        targetText: NestingTargetText);

    /// <summary>Place: a nested card's Jump to source (its press on a gone
    /// target is ANestedJumpToSourceOnAGoneTargetSaysItsSentence).</summary>
    [Theory]
    [InlineData("changed")]
    [InlineData("deleted")]
    public void ARefreshWaitsWhileTheKeysAreOnANestedCardsJumpToSource(string change) => Run(
        bench =>
        {
            Expander nested = TheNestedCardOpened(bench);
            ARefreshWaitsWhileTheKeysAreOn(bench, JumpToSource(nested, "inner.md"), change, NestingTargetText);
        },
        targetText: NestingTargetText);

    private static Expander TheNestedCardOpened(Bench bench)
    {
        bench.OpenThePopover("close");
        return TheNestedCard(bench);
    }

    /// <summary>Place: the unavailable body (D2). The target gone, the keys on
    /// the body that says so; the target comes back: the body is not collapsed
    /// under the keys and nothing is said; once the keys leave for Open source,
    /// the card is there.</summary>
    [Fact]
    public void ARefreshWaitsWhileTheKeysAreOnTheUnavailableBody() => Run(bench =>
    {
        bench.OpenThePopover("close");
        var gone = bench.Mark();
        File.Delete(bench.PathOf("target.md"));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheRefresh(gone), "premise: no refresh ran");
        Assert.True(bench.WaitFor(() => bench.Interactions.PopoverAutomationName == TheGoneTarget, 10000), "premise: the card did not turn unavailable");
        TextBox body = ShownShell.Descendants(bench.Layer!).OfType<TextBox>()
            .First(candidate => candidate.IsVisible && AutomationProperties.GetName(candidate) == "Preview content");
        Assert.True(body.Focus(), "premise: the unavailable body refused the keys");
        bench.Settle();
        using var witness = new Witness(bench);
        var mark = bench.Mark();

        bench.Write("target.md", TargetText);
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");

        AssertKept(bench, witness, body);
        Assert.True(body.IsVisible, $"the body that holds the keys was collapsed ({witness})");
        Assert.Equal(TheGoneTarget, bench.Interactions.PopoverAutomationName);
        Assert.True(bench.Interactions.RefreshWaitsForTheKeysForTests, "the refresh is not waiting for the keys");
        Assert.Empty(witness.Posts);

        Assert.True(bench.OpenSource!.Focus(), "premise: Open source refused the keys");
        Assert.True(bench.WaitFor(() => bench.Interactions.PopoverAutomationName == TheCard, 10000), $"the card did not come back once the keys left ({witness})");
        Assert.True(ReferenceEquals(bench.OpenSource, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.Empty(witness.Posts);
    });

    /// <summary>Place: a context menu opened on a field of the card (D8): the
    /// refresh waits while the menu holds the keys, and the menu's field is
    /// still there when it closes. When the keys go from the menu straight out
    /// of the popover (to the editor), the refresh no longer waits.</summary>
    [Theory]
    [InlineData("back-to-the-field")]
    [InlineData("out-to-the-editor")]
    public void ARefreshWaitsWhileTheKeysAreInAContextMenuOnTheCard(string leave) => Run(bench =>
    {
        bench.OpenThePopover("close");
        TextBox box = bench.CardText();
        var copy = new MenuItem { Header = "Copy" };
        var menu = new ContextMenu();
        _ = menu.Items.Add(copy);
        box.ContextMenu = menu;
        try
        {
            Assert.True(box.Focus(), "premise: the card's field refused the keys");
            menu.PlacementTarget = box;
            menu.IsOpen = true;
            bench.Settle();
            _ = copy.Focus();
            bench.Settle();
            if (!ReferenceEquals(copy, Keyboard.FocusedElement))
            {
                _ = KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu($"the field's menu left the keys on {bench.Where}");
            }

            EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
            using var witness = new Witness(bench);
            var mark = bench.Mark();

            TheTargetChanges(bench, "changed", TargetText);
            Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");

            Assert.True(menu.IsOpen, $"the menu closed ({witness})");
            Assert.True(ReferenceEquals(copy, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
            Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
            Assert.True(box.IsVisible, "the menu's field was collapsed");
            Assert.True(bench.Interactions.RefreshWaitsForTheKeysForTests, "the refresh is not waiting for the keys");
            Assert.Empty(witness.Posts);

            if (leave == "out-to-the-editor")
            {
                Assert.True(bench.Editor.FocusInputOwner(), "premise: the editor refused the keys");
                bench.Settle();
                Assert.True(
                    bench.WaitFor(() => TheChangeIsShown(bench, "changed") || bench.Tab.EditorInteractions?.IsPopoverOpen != true, 10000),
                    $"the refresh still waits after the keys left the popover from its field's menu ({witness})");
                return;
            }

            menu.IsOpen = false;
            Assert.True(box.Focus(), "premise: the field did not take the keys back");
            bench.Settle();
            Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
            Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
            Assert.True(bench.WaitFor(() => TheChangeIsShown(bench, "changed"), 10000), $"the card did not follow once the keys left ({witness})");
        }
        finally
        {
            menu.IsOpen = false;
        }
    });

    /// <summary>Place: a surface opened over the popover from the card (D3, the
    /// palette): the card is not rebuilt behind it, and its dismissal gives the
    /// keys back to the same field.</summary>
    [Fact]
    public void ARefreshWaitsWhileTheKeysAreInASurfaceOverTheCard() => Run(bench =>
    {
        bench.OpenThePopover("close");
        TextBox box = bench.CardText();
        Assert.True(box.Focus(), "premise: the card's field refused the keys");
        bench.Settle();
        EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
        bench.OpenThePalette();
        using var witness = new Witness(bench);
        var mark = bench.Mark();

        TheTargetChanges(bench, "changed", TargetText);
        Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");
        Assert.True(bench.Interactions.IsPopoverOpen, $"the popover closed under the palette ({witness})");
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
        Assert.True(bench.Interactions.RefreshWaitsForTheKeysForTests, "the refresh is not waiting for the keys");

        bench.CloseThePalette();
        Assert.True(ReferenceEquals(box, Keyboard.FocusedElement), $"the palette's Escape left the keys on {bench.Where} ({witness})");
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
        Assert.Empty(witness.Posts);

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(bench.WaitFor(() => TheChangeIsShown(bench, "changed"), 10000), $"the card did not follow once the keys left ({witness})");
    });

    /// <summary>Place: the card's field the window remembers while it is away
    /// (D7). A Refresh reloads the note and the target changes while the window
    /// is away: the reload carries whether the keys were in the card, so the
    /// card is not rebuilt under the remembered field and the return gives the
    /// keys back to it.</summary>
    [Fact]
    public void ARefreshWaitsWhileTheWindowIsAwayWithTheKeysInTheCard() => Run(bench =>
    {
        bench.OpenThePopover("close");
        TextBox box = bench.CardText();
        Assert.True(box.Focus(), "premise: the card's field refused the keys");
        bench.Settle();
        EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
        EditorInteractionCoordinator before = bench.Interactions;
        using var witness = new Witness(bench);

        _ = bench.AwayAndBack(() =>
        {
            var mark = bench.Mark();
            bench.Write("source.md", SourceText + "\nA line another program added.\n");
            bench.Write("target.md", ChangedTarget(TargetText));
            bench.Rescan(RescanReason.Explicit);
            Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran while away ({witness})");
        });

        Assert.NotSame(before, bench.Interactions);
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
        Assert.True(ReferenceEquals(box, Keyboard.FocusedElement), $"the return put the keys on {bench.Where} ({witness})");

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(bench.WaitFor(() => TheChangeIsShown(bench, "changed"), 10000), $"the card did not follow once the keys left ({witness})");
    });

    // ---- D1, D6, D10, D25 ----------------------------------------------------------

    private const string TwoSectionsSource =
        "# Source\n\nPlain prose here.\n\n![[target#Destination]]\n\nBetween.\n\n![[target#Other]]\n\nA citation [@doe] here.\n\n- [ ] a task\n";

    private const string TwoSectionsTarget = "# Lead\n\n## Destination\n\nSection body.\n\n## Other\n\nOther body.\n";

    /// <summary>D1: a note that embeds two sections of one note; the reader
    /// opened the second; another program adds a paragraph above both. The
    /// popover follows the section the reader opened, not the nearer one.</summary>
    [Fact]
    public void TheFollowKeepsTheSectionTheReaderOpened() => Run(
        bench =>
        {
            bench.OpenThePopoverAt("![[target#Other]]");
            const string other = "Embed preview for target. Embedded section: Other from target.md.";
            Assert.Equal(other, bench.Interactions.PopoverAutomationName);
            object held = Keyboard.FocusedElement;
            string title = bench.Interactions.PopoverTitle;
            using var witness = new Witness(bench);
            var mark = bench.Mark();

            bench.Write("source.md", TwoSectionsSource.Replace(
                "Plain prose here.\n",
                "A paragraph another program added at the top of this note, long enough to move both embeds.\n\nPlain prose here.\n",
                StringComparison.Ordinal));
            bench.Rescan(RescanReason.Watcher);
            Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");

            Assert.Equal(other, bench.Interactions.PopoverAutomationName);
            Assert.NotEqual(title, bench.Interactions.PopoverTitle);
            AssertKept(bench, witness, held);
            Assert.Empty(witness.Posts);
        },
        targetText: TwoSectionsTarget,
        sourceText: TwoSectionsSource);

    /// <summary>D6: a preview still loading when another writer's bytes remove
    /// its embed, or when the note is deleted: it is asked for again with the
    /// embed it showed, lands, and is said once.</summary>
    [Theory]
    [InlineData("removed")]
    [InlineData("deleted")]
    public void ALoadingPreviewWhoseEmbedIsGoneIsAskedForAgain(string route) => Run(bench =>
    {
        bench.Parking = true;
        bench.OpenThePopover("loading-close");
        object held = bench.PlaceTheKeys("loading-close");
        using var witness = new Witness(bench);

        if (route == "removed")
        {
            bench.Write("source.md", SourceText.Replace("![[target#Destination]]\n\n", string.Empty, StringComparison.Ordinal));
            Assert.True(bench.Tab.RebaselineToRead(bench.Session.ReadTextIdentified("source.md")), "premise: the tab did not adopt the bytes");
        }
        else
        {
            File.Delete(bench.PathOf("source.md"));
            bench.Rescan(RescanReason.Watcher);
        }

        bench.Settle();
        Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the loading popover closed ({witness})");
        bench.ReleaseTheResolves();
        Assert.True(
            bench.WaitFor(() => bench.Tab.EditorInteractions?.PopoverAutomationName == TheCard, 20000),
            $"the preview stayed on '{bench.Tab.EditorInteractions?.PopoverTitle}' ({witness})");
        Assert.Equal(1, witness.Posts.Count(post => post == TheCard));
        Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
    });

    /// <summary>D10: Open source's check throws something other than a vault
    /// error: the source opens as before, and no worker faults.</summary>
    [Fact]
    public void AnOpenSourceCheckThatThrowsOpensTheSourceAsBefore() => Run(bench =>
    {
        bench.OpenThePopover("open-source");
        _ = bench.PlaceTheKeys("open-source");
        bench.FailingChecks = true;

        bench.Interactions.OpenPopoverSourceCommand.Execute(null);

        Assert.True(
            bench.WaitFor(() => bench.Workspace.ActiveGroup.ActiveTab?.Path == "target.md", 10000),
            $"the press opened nothing ({bench.Workspace.ActiveGroup.ActiveTab?.Path})");
    });

    /// <summary>D25: a press whose check is still out when a reload replaces the
    /// tab's coordinator is answered by the new one: the target gone, its
    /// sentence is said and nothing opens.</summary>
    [Fact]
    public void APressAnsweredAfterAReloadIsAnsweredByTheNewSession() => Run(bench =>
    {
        bench.OpenThePopover("open-source");
        object held = bench.PlaceTheKeys("open-source");
        using var witness = new Witness(bench);
        bench.ParkingChecks = true;

        File.Delete(bench.PathOf("target.md"));
        bench.Interactions.OpenPopoverSourceCommand.Execute(null);
        Assert.True(bench.WaitFor(() => bench.ACheckIsParked, 10000), "premise: the press's check never started");
        EditorInteractionCoordinator before = bench.Interactions;
        bench.Write("source.md", SourceText + "\nA line another program added.\n");
        bench.Rescan(RescanReason.Watcher);
        Assert.NotSame(before, bench.Interactions);

        bench.ReleaseTheChecks();
        Assert.True(
            bench.WaitFor(() => witness.Posts.Contains(TheGoneTarget), 10000),
            $"the press was dropped ({witness})");
        Assert.Equal("source.md", bench.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
    });

    // ---- The delta red team (E1 is F8's peer-edit rows) ---------------------------

    /// <summary>E4: the keys in the card's text, the palette opened over the
    /// popover, and another program writes the note and its target, so the run
    /// reloads the tab with the palette open. The host's read waits while a
    /// surface is over the popover, so the carry is what says the keys were in
    /// the content: the card is not rebuilt behind the palette, its Escape gives
    /// the keys back to the same field, and the card follows once they
    /// leave.</summary>
    [Fact]
    public void ARefreshWaitsWhileTheKeysAreInASurfaceOverTheCardAcrossAReload() => Run(bench =>
    {
        bench.OpenThePopover("close");
        TextBox box = bench.CardText();
        Assert.True(box.Focus(), "premise: the card's field refused the keys");
        bench.Settle();
        EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
        EditorInteractionCoordinator before = bench.Interactions;
        bench.OpenThePalette();
        using var witness = new Witness(bench);
        var mark = bench.Mark();

        bench.Write("source.md", SourceText + "\nA line another program added.\n");
        bench.Write("target.md", ChangedTarget(TargetText));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");

        Assert.NotSame(before, bench.Interactions);
        Assert.True(bench.Interactions.IsPopoverOpen, $"the popover closed under the palette ({witness})");
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
        Assert.True(bench.Interactions.RefreshWaitsForTheKeysForTests, "the refresh is not waiting for the keys");

        bench.CloseThePalette();
        Assert.True(ReferenceEquals(box, Keyboard.FocusedElement), $"the palette's Escape left the keys on {bench.Where} ({witness})");
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
        Assert.Empty(witness.Posts);

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(bench.WaitFor(() => TheChangeIsShown(bench, "changed"), 10000), $"the card did not follow once the keys left ({witness})");
    });

    private const string TwiceSource =
        "# Source\n\n![[target#Destination]]\n\nBetween.\n\n![[target#Destination]]\n\nA citation [@doe] here.\n\n- [ ] a task\n";

    /// <summary>E5 (D1's occurrence rule): a note that embeds one section
    /// twice; the reader opened the second; another program adds a long
    /// paragraph between them, which moves the second farther than the first
    /// lies from the second's old place. The header names the second embed's
    /// new line: the follow keeps the occurrence the reader opened, not the
    /// nearest embed.</summary>
    [Fact]
    public void TheFollowKeepsTheOccurrenceTheReaderOpened() => Run(
        bench =>
        {
            bench.OpenThePopoverAt("![[target#Destination]]", last: true);
            Assert.EndsWith("source line 7", bench.Interactions.PopoverTitle, StringComparison.Ordinal);
            object held = Keyboard.FocusedElement;
            using var witness = new Witness(bench);
            var mark = bench.Mark();

            bench.Write("source.md", TwiceSource.Replace(
                "Between.\n",
                "Between.\n\n" + string.Concat(Enumerable.Repeat("A paragraph another program added between the two embeds. ", 6)) + "\n",
                StringComparison.Ordinal));
            bench.Rescan(RescanReason.Watcher);
            Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");

            Assert.True(
                bench.Interactions.PopoverTitle.EndsWith("source line 9", StringComparison.Ordinal),
                $"the header names another embed: '{bench.Interactions.PopoverTitle}' ({witness})");
            Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
            AssertKept(bench, witness, held);
            Assert.Empty(witness.Posts);
        },
        sourceText: TwiceSource);

    private const string NeighboursSource =
        "# Source\n\nPlain prose here.\n\n![[target#Destination]] ![[target#Other]]\n\nA citation [@doe] here.\n\n- [ ] a task\n";

    /// <summary>E6: two embeds on one line; the reader opened the second;
    /// another program removes it from the line. The line's other embed is a
    /// neighbour, not the shown one rewritten: the popover keeps what it shows
    /// and asks for nothing.</summary>
    [Fact]
    public void AnEmbedRemovedFromALineThatHoldsAnotherKeepsWhatThePopoverShows() => Run(
        bench =>
        {
            bench.OpenThePopoverAt("![[target#Other]]");
            const string other = "Embed preview for target. Embedded section: Other from target.md.";
            Assert.Equal(other, bench.Interactions.PopoverAutomationName);
            object held = Keyboard.FocusedElement;
            using var witness = new Witness(bench);
            int resolves = bench.EmbedResolves;
            var mark = bench.Mark();

            bench.Write("source.md", NeighboursSource.Replace(" ![[target#Other]]", string.Empty, StringComparison.Ordinal));
            bench.Rescan(RescanReason.Watcher);
            Assert.True(bench.WaitForTheFollow(mark), $"premise: no follow ran ({witness})");
            Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

            Assert.Equal(other, bench.Interactions.PopoverAutomationName);
            Assert.Equal(resolves, bench.EmbedResolves);
            AssertKept(bench, witness, held);
            Assert.Empty(witness.Posts);
        },
        targetText: TwoSectionsTarget,
        sourceText: NeighboursSource);

    private const string SecondOther = "# Second\n\n## Other\n\nThe second note's other body.\n";

    /// <summary>C1-1's second proof: two embeds on one line; the reader opened
    /// the second; another program rewrites it to another note's section and
    /// changes nothing else. The rewrite sits where the shown embed sat,
    /// between text that did not change, so the card follows it, and not the
    /// neighbour.</summary>
    [Fact]
    public void AnEmbedRewrittenBesideAnotherIsFollowed() => Run(
        bench =>
        {
            bench.OpenThePopoverAt("![[target#Other]]");
            object held = Keyboard.FocusedElement;
            using var witness = new Witness(bench);

            bench.Write("second.md", SecondOther);
            bench.Write("source.md", NeighboursSource.Replace("![[target#Other]]", "![[second#Other]]", StringComparison.Ordinal));
            bench.Rescan(RescanReason.Watcher);

            Assert.True(
                bench.WaitFor(
                    () => bench.Tab.EditorInteractions?.PopoverAutomationName == "Embed preview for second. Embedded section: Other from second.md.",
                    10000),
                $"the card did not follow the rewritten embed: '{bench.Tab.EditorInteractions?.PopoverAutomationName}' ({witness})");
            Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
            AssertKept(bench, witness, held);
            Assert.Empty(witness.Posts);
        },
        targetText: TwoSectionsTarget,
        sourceText: NeighboursSource);

    /// <summary>C1-1's third proof: another program renames the target and
    /// rewrites the embed's line around the rewritten link, and changes nothing
    /// else. No embed starts where the shown one started, but the line held
    /// that embed alone and its rewrite holds one embed, so the card follows
    /// it.</summary>
    [Fact]
    public void AnEmbedWhoseLineIsRewrittenIsFollowed() => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        using var witness = new Witness(bench);

        File.Move(bench.PathOf("target.md"), bench.PathOf("renamed.md"));
        bench.Write("source.md", SourceText.Replace("![[target#Destination]]", "See ![[renamed#Destination]]", StringComparison.Ordinal));
        bench.Rescan(RescanReason.Watcher);

        Assert.True(
            bench.WaitFor(
                () => bench.Tab.EditorInteractions?.PopoverAutomationName == "Embed preview for renamed. Embedded section: Destination from renamed.md.",
                10000),
            $"the card did not follow the embed on its rewritten line: '{bench.Tab.EditorInteractions?.PopoverAutomationName}' ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        AssertKept(bench, witness, held);
    });

    private const string StackedSource =
        "# Source\n\nPlain prose here.\n\n![[target#Destination]]\n![[other]]\n\nA citation [@doe] here.\n\n- [ ] a task\n";

    /// <summary>C1-1 (Codex, round 1): another program deletes the shown
    /// embed's line, and the line under it, which holds another embed alone,
    /// takes its number. That embed is not the shown one: nothing proves it is,
    /// so the popover keeps what it shows and asks for nothing, and a preview
    /// still loading resolves the embed it showed.</summary>
    [Theory]
    [InlineData("close")]
    [InlineData("card-text")]
    [InlineData("loading-close")]
    public void ADeletedLineKeepsWhatThePopoverShows(string keys) => Run(
        bench =>
        {
            bool loading = keys == "loading-close";
            bench.Parking = loading;
            bench.OpenThePopover(keys);
            object held = bench.PlaceTheKeys(keys);
            EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
            using var witness = new Witness(bench);
            int resolves = bench.EmbedResolves;
            var mark = bench.Mark();

            bench.Write("source.md", StackedSource.Replace("![[target#Destination]]\n", string.Empty, StringComparison.Ordinal));
            bench.Rescan(RescanReason.Watcher);
            Assert.True(bench.WaitForTheFollow(mark, andTheWorkers: !loading), $"premise: no follow ran ({witness})");

            if (loading)
            {
                bench.ReleaseTheResolves();
                Assert.True(
                    bench.WaitFor(() => bench.Tab.EditorInteractions?.PopoverAutomationName == TheCard, 20000),
                    $"the preview resolved another embed: '{bench.Tab.EditorInteractions?.PopoverAutomationName}' ({witness})");
                Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
                Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
                Assert.Equal(1, witness.Posts.Count(post => post == TheCard));
                Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
                return;
            }

            Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
            Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
            Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
            Assert.Equal(resolves, bench.EmbedResolves);
            Assert.False(bench.Interactions.RefreshWaitsForTheKeysForTests, "a refresh of another embed waits for the keys to leave");
            AssertKept(bench, witness, held);
            Assert.Empty(witness.Posts);
        },
        sourceText: StackedSource);

    private const string SameLengthTwin = "# Lead\n\n## Destination\n\nThe twin's section body.\n";

    /// <summary>C1-1's carried routes: another program changes the prose above
    /// the embed and rewrites the embed to another of the same length, so
    /// nothing proves the embed now at the shown one's place is the shown one,
    /// and the popover keeps what it shows. The reload carried the popover; its
    /// request (a card presented again, or a preview still loading asked for
    /// again) is keyed apart from that place, so Ctrl+E on the embed now there
    /// is asked for, not taken for the request the popover shows.</summary>
    [Theory]
    [InlineData("close")]
    [InlineData("loading-close")]
    public void CtrlEOnTheEmbedNowAtTheShownPlaceIsAskedFor(string keys) => Run(bench =>
    {
        bool loading = keys == "loading-close";
        bench.Parking = loading;
        bench.OpenThePopover(keys);
        _ = bench.PlaceTheKeys(keys);
        EditorInteractionCoordinator before = bench.Interactions;
        using var witness = new Witness(bench);
        var mark = bench.Mark();

        bench.Write("second.md", SameLengthTwin);
        bench.Write(
            "source.md",
            SourceText
                .Replace("Plain prose here.", "Plain prose HERE.", StringComparison.Ordinal)
                .Replace("![[target#Destination]]", "![[second#Destination]]", StringComparison.Ordinal));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheFollow(mark, andTheWorkers: !loading), $"premise: no follow ran ({witness})");
        Assert.NotSame(before, bench.Interactions);
        Assert.True(bench.Interactions.IsPopoverOpen, $"premise: the reload closed the popover ({witness})");

        bench.PressCtrlEAt("![[second");
        if (loading)
        {
            bench.ReleaseTheResolves();
        }

        Assert.True(
            bench.WaitFor(() => bench.Tab.EditorInteractions?.PopoverAutomationName.Contains("second", StringComparison.Ordinal) == true, 20000),
            $"Ctrl+E on the embed now there was taken for the shown one: '{bench.Tab.EditorInteractions?.PopoverAutomationName}' ({witness})");
    });

    /// <summary>E7: Open source pressed while its check is slow, and another
    /// program renames the target and rewrites the link to it before the check
    /// answers; the popover has followed the rewritten embed. The answer belongs
    /// to the embed that was pressed, which the popover no longer shows, so it is
    /// dropped: nothing is said, nothing opens, and the card stays.</summary>
    [Fact]
    public void APressAnsweredAfterTheCardWasRetargetedIsDropped() => Run(bench =>
    {
        bench.OpenThePopover("open-source");
        object held = bench.PlaceTheKeys("open-source");
        using var witness = new Witness(bench);
        bench.ParkingChecks = true;
        bench.Interactions.OpenPopoverSourceCommand.Execute(null);
        Assert.True(bench.WaitFor(() => bench.ACheckIsParked, 10000), "premise: the press's check never started");

        File.Move(bench.PathOf("target.md"), bench.PathOf("renamed.md"));
        bench.Write("source.md", SourceText.Replace("![[target#Destination]]", "![[renamed#Destination]]", StringComparison.Ordinal));
        bench.Rescan(RescanReason.Watcher);
        const string renamed = "Embed preview for renamed. Embedded section: Destination from renamed.md.";
        Assert.True(
            bench.WaitFor(() => bench.Tab.EditorInteractions?.PopoverAutomationName == renamed, 10000),
            $"premise: the card did not follow the rewritten embed: '{bench.Tab.EditorInteractions?.PopoverAutomationName}' ({witness})");
        var press = bench.Mark();

        bench.ReleaseTheChecks();
        Assert.True(bench.WaitForTheCheck(press), $"premise: the press was not answered ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        Assert.Equal(renamed, bench.Interactions.PopoverAutomationName);
        Assert.Equal("source.md", bench.Workspace.ActiveGroup.ActiveTab?.Path);
        AssertKept(bench, witness, held);
        Assert.Empty(witness.Posts);
    });

    /// <summary>E7: Open source pressed while its check is slow; a reload carries
    /// the popover; the reader closes it and opens the same embed's preview
    /// again before the check answers. The answer belongs to the popover that
    /// was pressed, which is gone, so it is dropped: the new popover stays open
    /// and nothing opens.</summary>
    [Fact]
    public void APressFromAPopoverClosedSinceIsDropped() => Run(bench =>
    {
        bench.OpenThePopover("open-source");
        _ = bench.PlaceTheKeys("open-source");
        using var witness = new Witness(bench);
        bench.ParkingChecks = true;
        bench.Interactions.OpenPopoverSourceCommand.Execute(null);
        Assert.True(bench.WaitFor(() => bench.ACheckIsParked, 10000), "premise: the press's check never started");
        EditorInteractionCoordinator before = bench.Interactions;
        bench.Write("source.md", SourceText + "\nA line another program added.\n");
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.NotSame(before, bench.Interactions);
        Assert.True(bench.Interactions.IsPopoverOpen, $"premise: the reload did not carry the popover ({witness})");

        bench.Interactions.ClosePopoverCommand.Execute(null);
        bench.Settle();
        Assert.False(bench.Interactions.IsPopoverOpen, "premise: the popover did not close");
        bench.OpenThePopover("close");
        var press = bench.Mark();

        bench.ReleaseTheChecks();
        Assert.True(bench.WaitForTheCheck(press), $"premise: the press was not answered ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        Assert.True(bench.Interactions.IsPopoverOpen, $"the old press closed the new popover ({witness})");
        Assert.Equal("source.md", bench.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.True(ReferenceEquals(bench.Close, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
    });

    /// <summary>C2-1 (Codex round 2): Open source pressed while its check is
    /// slow, and another program moves the target to another folder, or deletes
    /// it while a note of the same name stays in another; the card follows the
    /// embed to the note it resolves to now. The press checked a path the card
    /// no longer shows, so its answer is dropped: nothing is said, and the card
    /// and Open source keep the new path.</summary>
    [Theory]
    [InlineData("moved")]
    [InlineData("sibling")]
    public void AnOpenSourcePressOnATargetThatMovedSaysNothing(string change) => Run(bench =>
    {
        string from = "target.md";
        Directory.CreateDirectory(bench.PathOf("b"));
        if (change == "sibling")
        {
            Directory.CreateDirectory(bench.PathOf("a"));
            File.Move(bench.PathOf("target.md"), bench.PathOf("a/target.md"));
            bench.Write("b/target.md", TargetText);
            bench.Rescan(RescanReason.Watcher);
            Assert.True(bench.Quiesce(), "premise: the window never went quiet after the set-up");
            from = "a/target.md";
        }

        bench.OpenThePopover("open-source");
        Assert.Equal(from, bench.Interactions.PopoverSourcePath);
        object held = bench.PlaceTheKeys("open-source");
        using var witness = new Witness(bench);
        bench.ParkingChecks = true;
        bench.Interactions.OpenPopoverSourceCommand.Execute(null);
        Assert.True(bench.WaitFor(() => bench.ACheckIsParked, 10000), "premise: the press's check never started");

        if (change == "moved")
        {
            File.Move(bench.PathOf(from), bench.PathOf("b/target.md"));
        }
        else
        {
            File.Delete(bench.PathOf(from));
        }

        bench.Rescan(RescanReason.Watcher);
        const string followed = "Embed preview for target. Embedded section: Destination from b/target.md.";
        Assert.True(
            bench.WaitFor(
                () => bench.Tab.EditorInteractions is { PopoverSourcePath: "b/target.md", PopoverAutomationName: followed },
                10000),
            $"premise: the card did not follow the embed to b/target.md: '{bench.Tab.EditorInteractions?.PopoverAutomationName}' ({witness})");
        var press = bench.Mark();

        bench.ReleaseTheChecks();
        Assert.True(bench.WaitForTheCheck(press), $"premise: the press was not answered ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        Assert.Equal(followed, bench.Interactions.PopoverAutomationName);
        Assert.Equal("b/target.md", bench.Interactions.PopoverSourcePath);
        Assert.True(bench.Interactions.CanOpenPopoverSource, "Open source went off under the keys");
        Assert.Equal("source.md", bench.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Empty(witness.Posts);
        AssertKept(bench, witness, held);
    });

    /// <summary>C2-1 (Codex round 2), the target not gone: Open source pressed
    /// while its check is slow, and another program writes a note of the same
    /// name nearer the source, which the card follows. The note the press
    /// checked is still there, but the card no longer shows it, so the answer
    /// is dropped: nothing opens and nothing is said.</summary>
    [Fact]
    public void AnOpenSourcePressOnATargetANearerNoteReplacedOpensNothing() => Run(bench =>
    {
        Directory.CreateDirectory(bench.PathOf("b"));
        File.Move(bench.PathOf("target.md"), bench.PathOf("b/target.md"));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.Quiesce(), "premise: the window never went quiet after the set-up");
        bench.OpenThePopover("open-source");
        Assert.Equal("b/target.md", bench.Interactions.PopoverSourcePath);
        object held = bench.PlaceTheKeys("open-source");
        using var witness = new Witness(bench);
        bench.ParkingChecks = true;
        bench.Interactions.OpenPopoverSourceCommand.Execute(null);
        Assert.True(bench.WaitFor(() => bench.ACheckIsParked, 10000), "premise: the press's check never started");

        bench.Write("target.md", TargetText);
        bench.Rescan(RescanReason.Watcher);
        Assert.True(
            bench.WaitFor(() => bench.Tab.EditorInteractions is { PopoverSourcePath: "target.md", PopoverAutomationName: TheCard }, 10000),
            $"premise: the card did not follow the embed to the nearer note: '{bench.Tab.EditorInteractions?.PopoverAutomationName}' ({witness})");
        // The press's own coordinator counts the answer: a press that opens
        // its note takes the tab away from this one.
        EditorInteractionCoordinator pressedIn = bench.Interactions;
        int answered = pressedIn.SourceChecksAnsweredForTests;

        bench.ReleaseTheChecks();
        Assert.True(
            bench.WaitFor(() => pressedIn.SourceChecksAnsweredForTests > answered, 15000),
            $"premise: the press was not answered ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        Assert.Equal("source.md", bench.Workspace.ActiveGroup.ActiveTab?.Path);
        Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
        Assert.Equal("target.md", bench.Interactions.PopoverSourcePath);
        Assert.Empty(witness.Posts);
        AssertKept(bench, witness, held);
    });

    /// <summary>C2-1 (Codex round 2), a nested card: its Jump to source pressed
    /// while the check is slow; the keys go back to Close, and another program
    /// moves the nested note to another folder, so the card is built again with
    /// the nested card on the new path. No nested card shows the path the press
    /// checked, so its answer is dropped: nothing is said and nothing
    /// opens.</summary>
    [Fact]
    public void ANestedJumpToSourceOnANoteThatMovedSaysNothing() => Run(
        bench =>
        {
            Expander nested = TheNestedCardOpened(bench);
            Button jump = JumpToSource(nested, "inner.md");
            Assert.True(jump.Focus(), "premise: the nested Jump to source refused the keys");
            bench.Settle();
            using var witness = new Witness(bench);
            bench.ParkingChecks = true;
            jump.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, jump));
            Assert.True(bench.WaitFor(() => bench.ACheckIsParked, 10000), "premise: the press's check never started");
            Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
            bench.Settle();

            Directory.CreateDirectory(bench.PathOf("b"));
            File.Move(bench.PathOf("inner.md"), bench.PathOf("b/inner.md"));
            bench.Rescan(RescanReason.Watcher);
            Assert.True(
                bench.WaitFor(() => NestedSourcePaths(bench.Tab.EditorInteractions?.PopoverEmbedRoot).SequenceEqual(new[] { "b/inner.md" }), 10000),
                $"premise: the card was not built again with the nested card on b/inner.md: "
                    + $"{string.Join(", ", NestedSourcePaths(bench.Tab.EditorInteractions?.PopoverEmbedRoot))} ({witness})");
            var press = bench.Mark();

            bench.ReleaseTheChecks();
            Assert.True(bench.WaitForTheCheck(press), $"premise: the press was not answered ({witness})");
            Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

            Assert.Empty(witness.Posts);
            Assert.Equal("source.md", bench.Workspace.ActiveGroup.ActiveTab?.Path);
            Assert.True(bench.Interactions.IsPopoverOpen, $"the press closed the popover ({witness})");
            Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
            Assert.True(ReferenceEquals(bench.Close, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        },
        targetText: NestingTargetText);

    /// <summary>Each nested card's source path under <paramref name="node"/>,
    /// outermost first.</summary>
    private static IEnumerable<string?> NestedSourcePaths(EditorEmbedPreviewNode? node) =>
        node?.Parts
            .Where(part => part.Nested is not null)
            .SelectMany(part => NestedSourcePaths(part.Nested).Prepend(part.Nested!.SourcePath))
        ?? [];

    // ---- C3-1 and C3-2 (Codex round 3): work that waits, across a reload and ----------
    // ---- wherever the keys go ----------------------------------------------------------

    /// <summary>The card's own Jump to source, with the keys on it, pressed on a
    /// target another program deleted: its check is answered, the sentence is
    /// said once, and the card is kept while the keys are on the button
    /// (D4).</summary>
    private static Button APressOnAGoneTargetWaitsForTheKeys(Bench bench, Witness witness)
    {
        Button jump = JumpToSource(bench.Card(), "target.md");
        var press = bench.Mark();
        File.Delete(bench.PathOf("target.md"));
        jump.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, jump));
        Assert.True(bench.WaitForTheCheck(press), $"premise: the press was not answered ({witness})");
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);
        Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
        Assert.True(bench.Interactions.PressTurnWaitsForTheKeysForTests, $"premise: the press's turn does not wait for the keys ({witness})");
        return jump;
    }

    private static Button TheKeysOnTheCardsJumpToSource(Bench bench)
    {
        bench.OpenThePopover("close");
        Button jump = JumpToSource(bench.Card(), "target.md");
        Assert.True(jump.Focus(), "premise: the card's Jump to source refused the keys");
        bench.Settle();
        return jump;
    }

    /// <summary>C3-1 (Codex round 3): the press's turn waits for the keys (as
    /// above); then another program removes the embed, or rewrites its line
    /// together with another change, so the follow proves no embed, and the
    /// run reloads the note into a new coordinator. The turn is carried with
    /// the popover: once the keys leave for Close, the card turns to the
    /// not-found card, and nothing more is said.</summary>
    [Theory]
    [InlineData("removed")]
    [InlineData("rewritten")]
    public void APressTurnThatWaitsForTheKeysIsCarriedAcrossAReload(string change) => Run(bench =>
    {
        Button jump = TheKeysOnTheCardsJumpToSource(bench);
        EditorInteractionCoordinator before = bench.Interactions;
        using var witness = new Witness(bench);
        _ = APressOnAGoneTargetWaitsForTheKeys(bench, witness);

        var mark = bench.Mark();
        bench.Write(
            "source.md",
            change == "removed"
                ? SourceText.Replace("![[target#Destination]]\n\n", string.Empty, StringComparison.Ordinal)
                : SourceText.Replace("![[target#Destination]]", "Rewritten: ![[target#Destination]]", StringComparison.Ordinal)
                    + "\nA line another program added.\n");
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheFollow(mark), $"premise: no follow ran ({witness})");
        Assert.NotSame(before, bench.Interactions);
        Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
        Assert.True(ReferenceEquals(jump, Keyboard.FocusedElement), $"premise: the reload moved the keys to {bench.Where} ({witness})");

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(
            bench.WaitFor(() => TheChangeIsShown(bench, "deleted"), 10000),
            $"the card did not turn to the not-found card once the keys left: '{bench.Interactions.PopoverAutomationName}' ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.True(ReferenceEquals(bench.Close, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);
    });

    /// <summary>C3-1: the same carried turn, but the rewrite points the embed
    /// at another note, which the follow after the reload proves and resolves;
    /// its card waits for the keys, and, an outcome that shows a target, asked
    /// for after the press, it drops the turn (red team 2's M1). Once the keys
    /// leave, that card is shown, and nothing more is said.</summary>
    [Fact]
    public void ACarriedPressTurnOnAPopoverThatNowPointsElsewhereIsDropped() => Run(bench =>
    {
        Button jump = TheKeysOnTheCardsJumpToSource(bench);
        EditorInteractionCoordinator before = bench.Interactions;
        using var witness = new Witness(bench);
        _ = APressOnAGoneTargetWaitsForTheKeys(bench, witness);

        var mark = bench.Mark();
        bench.Write("source.md", SourceText.Replace("![[target#Destination]]", "![[inner]]", StringComparison.Ordinal));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");
        Assert.NotSame(before, bench.Interactions);
        Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
        Assert.True(ReferenceEquals(jump, Keyboard.FocusedElement), $"premise: the reload moved the keys to {bench.Where} ({witness})");

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(
            bench.WaitFor(() => bench.Interactions.PopoverAutomationName.StartsWith("Embed preview for inner.", StringComparison.Ordinal), 10000),
            $"the card did not follow to inner once the keys left: '{bench.Interactions.PopoverAutomationName}' ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.DoesNotContain("Target not found", bench.Interactions.PopoverAutomationName, StringComparison.Ordinal);
        Assert.NotNull(bench.Interactions.PopoverEmbedRoot);
        Assert.True(ReferenceEquals(bench.Close, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);
    });

    /// <summary>C3-2 (Codex round 3): the keys in a loading preview; a
    /// same-path peer's edit, mirrored, queues the ask-again; the keys leave
    /// the popover before it runs, by a UI Automation focus move on the editor,
    /// or by a window chord queued at Input priority. The ask-again acts in the
    /// opening the change kept: the preview resolves, nothing more is said
    /// (the chord's own region sentence is the move's), and the keys stay
    /// where they went.</summary>
    [Theory]
    [InlineData("automation")]
    [InlineData("input")]
    public void ALoadingPreviewIsAskedForAgainWhereverTheKeysWent(string move) => Run(
        bench =>
        {
            bench.Parking = true;
            bench.OpenThePopover("loading-close");
            _ = bench.PlaceTheKeys("loading-close");
            using var witness = new Witness(bench);

            bench.Peer!.Text += "x";
            Assert.True(bench.Tab.IsDirty, "premise: the peer's edit was not mirrored");
            TheKeysLeaveBeforeTheQueuedWork(bench, move);
            object went = Keyboard.FocusedElement;
            string[] saidByTheMove = [.. witness.Posts];
            Assert.False(bench.KeysInPopover, $"premise: the keys are still in the popover ({witness})");
            Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"premise: the move closed the loading popover ({witness})");

            bench.ReleaseTheResolves();
            Assert.True(
                bench.WaitFor(() => bench.Interactions.PopoverAutomationName == TheCard, 20000),
                $"the preview never resolved: '{bench.Interactions.PopoverTitle}' ({witness})");
            Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
            Assert.True(bench.Interactions.IsPopoverOpen, $"the resolved popover closed ({witness})");
            Assert.Equal(saidByTheMove, witness.Posts);
            Assert.True(ReferenceEquals(went, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        },
        peer: true);

    /// <summary>C3-2: the same queued ask-again, but the popover is closed
    /// before it runs: it asks for nothing, the popover stays closed, and
    /// nothing is said.</summary>
    [Fact]
    public void AnAskAgainQueuedForAPopoverClosedSinceAsksForNothing() => Run(
        bench =>
        {
            bench.Parking = true;
            bench.OpenThePopover("loading-close");
            _ = bench.PlaceTheKeys("loading-close");
            using var witness = new Witness(bench);
            int resolves = bench.EmbedResolves;

            bench.Peer!.Text += "x";
            Assert.True(bench.Tab.IsDirty, "premise: the peer's edit was not mirrored");
            bench.Interactions.ClosePopoverCommand.Execute(null);
            Assert.False(bench.Interactions.IsPopoverOpen, "premise: Close did not close the popover");
            bench.Settle();
            Assert.Equal(resolves, bench.EmbedResolves);

            bench.ReleaseTheResolves();
            Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
            Assert.False(bench.Interactions.IsPopoverOpen, $"the ask-again opened the popover again ({witness})");
            Assert.Equal(resolves, bench.EmbedResolves);
            Assert.Empty(witness.Posts);
        },
        peer: true);

    /// <summary>C3-2, the follow: two lines inserted above the embed and the
    /// note reloaded with the keys on Close; the new coordinator's links are
    /// still being read when the keys leave the popover for the editor. The
    /// follow acts in the opening the reload carried: the header names the
    /// embed's new line, nothing is said, and the keys stay in the
    /// editor.</summary>
    [Fact]
    public void AFollowActsInItsOpeningWhereverTheKeysWent() => Run(bench =>
    {
        bench.OpenThePopover("close");
        _ = bench.PlaceTheKeys("close");
        using var witness = new Witness(bench);
        bench.ParkingLinks = true;

        bench.Write("source.md", SourceText.Replace("Plain prose here.\n", "Plain prose here.\n\nTwo lines another program added.\n\n", StringComparison.Ordinal));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitFor(() => bench.LinksAreParked, 10000), $"premise: the reloaded note's links are not being read ({witness})");
        Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the reload closed the popover ({witness})");
        Assert.EndsWith("source line 5", bench.Interactions.PopoverTitle, StringComparison.Ordinal);

        TheKeysLeaveBeforeTheQueuedWork(bench, "automation");
        object went = Keyboard.FocusedElement;
        Assert.False(bench.KeysInPopover, $"premise: the keys are still in the popover ({witness})");

        bench.ReleaseTheLinks();
        Assert.True(
            bench.WaitFor(() => bench.Interactions.PopoverTitle.EndsWith("source line 8", StringComparison.Ordinal), 10000),
            $"the header does not name the embed's new line: '{bench.Interactions.PopoverTitle}' ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.True(bench.Interactions.IsPopoverOpen, $"the popover closed ({witness})");
        Assert.Empty(witness.Posts);
        Assert.True(ReferenceEquals(went, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
    });

    /// <summary>The keys leave the popover before the work an outside change
    /// queued at Background priority runs: a UI Automation focus move on the
    /// editor's text area (a screen reader's, which the window serves before
    /// that work), or Ctrl+Alt+Left from Close queued at Input priority, a
    /// window chord that acts behind the popover (TR-7) and gives the keys to
    /// the Files region, the pane being the leftmost. (Ctrl+Alt+Right would
    /// give them to the peer's pane, whose tab's activation closes the
    /// popover, as any other tab's does.)</summary>
    private static void TheKeysLeaveBeforeTheQueuedWork(Bench bench, string move)
    {
        if (move == "automation")
        {
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(bench.Editor.TextArea);
            peer.SetFocus();
        }
        else
        {
            Button close = bench.Close!;
            _ = bench.Shell.Dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                new Action(() => _ = bench.Press(close, Key.Left, ModifierKeys.Control | ModifierKeys.Alt, settle: false)));
        }

        bench.Settle();
    }

    // ---- The second delta red team: M1, R0, M2, L1 and L2 -------------------------

    /// <summary>The shown embed's line rewritten together with another change
    /// in the same write: a write the follow proves nothing in (C1-1).</summary>
    private static string AnUnprovedWrite(string text) =>
        text.Replace("![[target#Destination]]", "Rewritten: ![[target#Destination]]", StringComparison.Ordinal)
            + "\nA line another program added.\n";

    /// <summary>Two lines added above the embed, which moves it from line 5
    /// to line 8.</summary>
    private static string TwoLinesAddedAbove(string text) =>
        text.Replace("Plain prose here.\n", "Plain prose here.\n\nTwo lines another program added.\n\n", StringComparison.Ordinal);

    /// <summary>M1: the press's turn waits for the keys, the target gone when
    /// its check ran; the target comes back with the same bytes, and the run's
    /// refresh finds the card unchanged, on its line, or moved by two lines
    /// another program added above it (a reload, which carries the turn). That
    /// outcome shows the target and was asked for after the press, so the
    /// newer state wins: once the keys leave for Close the card is kept, and
    /// nothing more is said.</summary>
    [Theory]
    [InlineData("same-line")]
    [InlineData("moved")]
    public void APressTurnOnATargetBackUnchangedIsDropped(string where) => Run(bench =>
    {
        _ = TheKeysOnTheCardsJumpToSource(bench);
        using var witness = new Witness(bench);
        _ = APressOnAGoneTargetWaitsForTheKeys(bench, witness);

        var mark = bench.Mark();
        bench.Write("target.md", TargetText);
        if (where == "moved")
        {
            bench.Write("source.md", TwoLinesAddedAbove(SourceText));
        }

        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");
        Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
        Assert.EndsWith(where == "moved" ? "source line 8" : "source line 5", bench.Interactions.PopoverTitle, StringComparison.Ordinal);

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
        Assert.True(ReferenceEquals(bench.Close, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);
    });

    /// <summary>L1: the press's turn waits; the target comes back changed, and
    /// the run's refresh, which shows it, waits for the keys and drops the turn
    /// (M1's rule); then another program's write that the follow proves
    /// nothing in reloads the note. No turn is carried, so once the keys leave
    /// for Close the card is kept, and nothing more is said.</summary>
    [Fact]
    public void APressTurnWhoseTargetCameBackIsNotCarriedAcrossAReload() => Run(bench =>
    {
        Button jump = TheKeysOnTheCardsJumpToSource(bench);
        EditorInteractionCoordinator before = bench.Interactions;
        using var witness = new Witness(bench);
        _ = APressOnAGoneTargetWaitsForTheKeys(bench, witness);

        var back = bench.Mark();
        bench.Write("target.md", ChangedTarget(TargetText));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheRefresh(back), $"premise: no refresh ran ({witness})");
        Assert.True(bench.Interactions.RefreshWaitsForTheKeysForTests, $"premise: the refresh does not wait for the keys ({witness})");

        var reload = bench.Mark();
        bench.Write("source.md", AnUnprovedWrite(SourceText));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheFollow(reload), $"premise: no follow ran ({witness})");
        Assert.NotSame(before, bench.Interactions);
        Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
        Assert.True(ReferenceEquals(jump, Keyboard.FocusedElement), $"premise: the reload moved the keys to {bench.Where} ({witness})");

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
        Assert.True(ReferenceEquals(bench.Close, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);
    });

    /// <summary>M1's other half: the press's turn waits; the run finds the
    /// target still gone, and its unavailable outcome, which agrees with the
    /// press, waits for the keys and keeps the turn; then a write the follow
    /// proves nothing in reloads the note. The turn is carried, so once the
    /// keys leave for Close the card turns to the not-found card, and nothing
    /// more is said.</summary>
    [Fact]
    public void APressTurnWhoseTargetIsStillGoneIsCarriedAcrossAReload() => Run(bench =>
    {
        Button jump = TheKeysOnTheCardsJumpToSource(bench);
        EditorInteractionCoordinator before = bench.Interactions;
        using var witness = new Witness(bench);
        _ = APressOnAGoneTargetWaitsForTheKeys(bench, witness);

        var gone = bench.Mark();
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheRefresh(gone), $"premise: no refresh ran ({witness})");
        Assert.True(bench.Interactions.RefreshWaitsForTheKeysForTests, $"premise: the refresh does not wait for the keys ({witness})");

        var reload = bench.Mark();
        bench.Write("source.md", AnUnprovedWrite(SourceText));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheFollow(reload), $"premise: no follow ran ({witness})");
        Assert.NotSame(before, bench.Interactions);
        Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
        Assert.True(ReferenceEquals(jump, Keyboard.FocusedElement), $"premise: the reload moved the keys to {bench.Where} ({witness})");

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(
            bench.WaitFor(() => TheChangeIsShown(bench, "deleted"), 10000),
            $"the card did not turn to the not-found card once the keys left: '{bench.Interactions.PopoverAutomationName}' ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.True(ReferenceEquals(bench.Close, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);
    });

    /// <summary>R0, pinned as it is: a refresh asked before the press, showing
    /// the target another program changed, waits for the keys; then another
    /// program deletes the target and the press finds it gone, and the sentence
    /// is said once. Once the keys leave for Close, the older outcome is
    /// presented and the turn yields to it (the card no longer shows what the
    /// press was answered on). The Watcher run the deletion starts then turns
    /// the card to the not-found card, with nothing more said.</summary>
    [Fact]
    public void APressTurnYieldsToARefreshAskedBeforeItAndTheNextRunCatchesUp() => Run(bench =>
    {
        _ = TheKeysOnTheCardsJumpToSource(bench);
        using var witness = new Witness(bench);

        var changed = bench.Mark();
        bench.Write("target.md", ChangedTarget(TargetText));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheRefresh(changed), $"premise: no refresh ran ({witness})");
        Assert.True(bench.Interactions.RefreshWaitsForTheKeysForTests, $"premise: the refresh does not wait for the keys ({witness})");
        Assert.False(TheChangeIsShown(bench, "changed"), $"premise: the refresh did not wait ({witness})");

        _ = APressOnAGoneTargetWaitsForTheKeys(bench, witness);

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.True(TheChangeIsShown(bench, "changed"), $"the older outcome was not presented: '{bench.Interactions.PopoverAutomationName}' ({witness})");
        Assert.False(bench.Interactions.PressTurnWaitsForTheKeysForTests, $"the turn still waits ({witness})");
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);

        var run = bench.Mark();
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheRefresh(run), $"premise: no refresh ran ({witness})");
        Assert.True(
            bench.WaitFor(() => TheChangeIsShown(bench, "deleted"), 10000),
            $"the deletion's run did not turn the card to the not-found card: '{bench.Interactions.PopoverAutomationName}' ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.True(ReferenceEquals(bench.Close, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.Equal(new[] { TheGoneTarget }, witness.Posts);
    });

    /// <summary>M2: the keys on Close of a card, or of the not-found card of a
    /// target another program deleted; a write that the follow proves nothing
    /// in reloads the note and asks for nothing. Later only the target changes,
    /// or is written again: the note's text is still the one that write left,
    /// so the run resolves the shown link again in place, and the popover shows
    /// the target as it is now, with nothing said.</summary>
    [Theory]
    [InlineData("card")]
    [InlineData("unavailable")]
    public void ACardKeptOverAnUnprovedWriteFollowsItsTargetsChange(string shows) => Run(bench =>
    {
        bench.OpenThePopover("close");
        object held = bench.PlaceTheKeys("close");
        if (shows == "unavailable")
        {
            var gone = bench.Mark();
            File.Delete(bench.PathOf("target.md"));
            bench.Rescan(RescanReason.Watcher);
            Assert.True(bench.WaitForTheRefresh(gone), "premise: no refresh ran");
            Assert.True(bench.WaitFor(() => bench.Interactions.PopoverAutomationName == TheGoneTarget, 10000), "premise: the card did not turn unavailable");
        }

        string shown = bench.Interactions.PopoverAutomationName;
        using var witness = new Witness(bench);
        int resolves = bench.EmbedResolves;
        var mark = bench.Mark();

        bench.Write("source.md", AnUnprovedWrite(SourceText));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheFollow(mark), $"premise: no follow ran ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.Equal(shown, bench.Interactions.PopoverAutomationName);
        Assert.Equal(resolves, bench.EmbedResolves);

        bench.Write("target.md", shows == "card" ? ChangedTarget(TargetText) : TargetText);
        bench.Rescan(RescanReason.Watcher);
        Assert.True(
            bench.WaitFor(
                () => shows == "card" ? TheChangeIsShown(bench, "changed") : bench.Tab.EditorInteractions?.PopoverAutomationName == TheCard,
                10000),
            $"the popover did not follow its target: '{bench.Tab.EditorInteractions?.PopoverAutomationName}' ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        AssertKept(bench, witness, held);
        Assert.Empty(witness.Posts);
    });

    /// <summary>L2: a preview still loading; the note's bytes, two lines added
    /// above the embed, are indexed and adopted in place, as an admitted
    /// operation's write is (core's scan, then the tab's adoption, no reload).
    /// The preview is asked for again with the embed it shows, in the same
    /// opening, so the follow, once the note's links are read, proves the
    /// embed on its new line and asks for it there: the header names the new
    /// line, the sentence is said once, and the keys stay on Close.</summary>
    [Fact]
    public void ALoadingPreviewWhoseEmbedMovedWithoutAReloadNamesItsNewLine() => Run(bench =>
    {
        bench.Parking = true;
        bench.OpenThePopover("loading-close");
        object held = bench.PlaceTheKeys("loading-close");
        EditorInteractionCoordinator before = bench.Interactions;
        using var witness = new Witness(bench);
        var mark = bench.Mark();

        bench.Write("source.md", TwoLinesAddedAbove(SourceText));
        using (var cancel = new CancelToken())
        {
            _ = bench.Session.Rescan(cancel);
        }

        Assert.True(bench.Tab.RebaselineToRead(bench.Session.ReadTextIdentified("source.md")), "premise: the tab did not adopt the bytes");
        Assert.True(bench.WaitForTheFollow(mark, andTheWorkers: false), $"premise: no follow ran ({witness})");
        Assert.Same(before, bench.Interactions);

        bench.ReleaseTheResolves();
        Assert.True(
            bench.WaitFor(() => bench.Interactions.PopoverAutomationName == TheCard, 20000),
            $"the preview never resolved: '{bench.Interactions.PopoverTitle}' ({witness})");
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
        Assert.EndsWith("source line 8", bench.Interactions.PopoverTitle, StringComparison.Ordinal);
        Assert.Equal(1, witness.Posts.Count(post => post == TheCard));
        Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
    });

    private const string SecondAboveSource =
        "# Source\n\n![[second#Destination]]\n\n![[target#Destination]]\n\nA citation [@doe] here.\n\n- [ ] a task\n";

    /// <summary>L2, a dirty tab: a preview still loading of the note's second
    /// embed; a same-path peer's edit, mirrored, removes the first, an embed of
    /// another note spelled at the same length, so the shown one now sits at
    /// the first one's old place. The tab's links describe the saved note,
    /// where that place holds the first embed, so the follow does not follow
    /// them: the preview is asked for again with the embed it shows, and it
    /// resolves that embed.</summary>
    [Fact]
    public void ALoadingPreviewOnADirtyTabResolvesTheEmbedItShows() => Run(
        bench =>
        {
            bench.Write("second.md", SameLengthTwin);
            bench.Rescan(RescanReason.Watcher);
            Assert.True(bench.Quiesce(), "premise: the window never went quiet after the set-up");
            bench.Parking = true;
            bench.OpenThePopover("loading-close");
            object held = bench.PlaceTheKeys("loading-close");
            using var witness = new Witness(bench);
            var mark = bench.Mark();

            bench.Peer!.Text = bench.Peer.Text.Replace("![[second#Destination]]\n\n", string.Empty, StringComparison.Ordinal);
            Assert.True(bench.Tab.IsDirty, "premise: the peer's edit was not mirrored");
            Assert.True(bench.WaitForTheFollow(mark, andTheWorkers: false), $"premise: no follow ran ({witness})");

            bench.ReleaseTheResolves();
            Assert.True(
                bench.WaitFor(() => !bench.Interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal), 20000),
                $"the preview never resolved: '{bench.Interactions.PopoverTitle}' ({witness})");
            Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");
            Assert.Equal(TheCard, bench.Interactions.PopoverAutomationName);
            Assert.Equal(new[] { TheCard }, witness.Posts);
            Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        },
        peer: true,
        sourceText: SecondAboveSource);

    /// <summary>E12 (D18): the reader opened the nested card of what the shown
    /// section embeds; another program adds another embed before it. The card
    /// is built again from the same note, the reader's nested card is still
    /// open, matched by its target, and the new one starts as built.</summary>
    [Fact]
    public void ARefreshKeepsANestedCardsExpansionByItsTarget() => Run(
        bench =>
        {
            bench.OpenThePopover("close");
            object held = bench.PlaceTheKeys("close");
            Expander inner = TheNestedCard(bench);
            Assert.Equal("inner", inner.Tag);
            using var witness = new Witness(bench);

            bench.Write("target.md", NestingTargetText.Replace("![[inner]]", "![[other]]\n\n![[inner]]", StringComparison.Ordinal));
            bench.Rescan(RescanReason.Watcher);
            Assert.True(
                bench.WaitFor(() => NestedExpanders(bench).Any(expander => Equals(expander.Tag, "other")), 10000),
                $"premise: the card did not follow ({witness})");
            Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

            Expander[] nested = NestedExpanders(bench);
            Assert.True(nested.Single(expander => Equals(expander.Tag, "inner")).IsExpanded, "the reader's nested card was closed by the rebuild");
            Assert.False(nested.Single(expander => Equals(expander.Tag, "other")).IsExpanded, "the new nested card took the reader's expansion");
            AssertKept(bench, witness, held);
        },
        targetText: NestingTargetText);

    private static Expander[] NestedExpanders(Bench bench) =>
        [.. ShownShell.Descendants(bench.Card()).OfType<Expander>().Where(expander => expander.Tag is string)];

    // ---- E10: each place the keys can rest that had no fact of its own ------------

    /// <summary>The target deleted with the keys on Close: the card turns to
    /// core's unavailable text, whose body is returned.</summary>
    private static TextBox TheUnavailableBody(Bench bench)
    {
        bench.OpenThePopover("close");
        var gone = bench.Mark();
        File.Delete(bench.PathOf("target.md"));
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.WaitForTheRefresh(gone), "premise: no refresh ran");
        Assert.True(bench.WaitFor(() => bench.Interactions.PopoverAutomationName == TheGoneTarget, 10000), "premise: the card did not turn unavailable");
        return ShownShell.Descendants(bench.Layer!).OfType<TextBox>()
            .First(candidate => candidate.IsVisible && AutomationProperties.GetName(candidate) == "Preview content");
    }

    private static void TheTargetComesBack(Bench bench)
    {
        bench.Write("target.md", TargetText);
        bench.Rescan(RescanReason.Watcher);
    }

    private static TextBox TheNestedCardsText(Expander nested) =>
        ShownShell.Descendants(nested).OfType<TextBox>()
            .First(candidate => candidate.IsVisible && AutomationProperties.GetName(candidate) == "Embedded content");

    /// <summary>A context menu opened on <paramref name="field"/>, inside the
    /// popover's content, with the keys on its item: the refresh
    /// <paramref name="change"/> starts waits while the menu holds the keys, the
    /// field is neither collapsed nor rebuilt, and nothing is said; once the
    /// menu closes and the keys leave for Close, it lands.</summary>
    private static void ARefreshWaitsWhileAMenuOn(Bench bench, TextBox field, Action change, Func<bool> landed)
    {
        var copy = new MenuItem { Header = "Copy" };
        var menu = new ContextMenu();
        _ = menu.Items.Add(copy);
        field.ContextMenu = menu;
        try
        {
            Assert.True(field.Focus(), "premise: the field refused the keys");
            menu.PlacementTarget = field;
            menu.IsOpen = true;
            bench.Settle();
            _ = copy.Focus();
            bench.Settle();
            if (!ReferenceEquals(copy, Keyboard.FocusedElement))
            {
                _ = KeysFirstRecorder.SkipWhereTheDesktopRefusesTheMenu($"the field's menu left the keys on {bench.Where}");
            }

            EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
            string name = bench.Interactions.PopoverAutomationName;
            using var witness = new Witness(bench);
            var mark = bench.Mark();

            change();
            Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");

            Assert.True(menu.IsOpen, $"the menu closed ({witness})");
            Assert.True(ReferenceEquals(copy, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
            Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
            Assert.Equal(name, bench.Interactions.PopoverAutomationName);
            Assert.True(field.IsVisible, "the menu's field was collapsed");
            Assert.True(bench.Interactions.RefreshWaitsForTheKeysForTests, "the refresh is not waiting for the keys");
            Assert.Empty(witness.Posts);

            menu.IsOpen = false;
            Assert.True(field.Focus(), "premise: the field did not take the keys back");
            bench.Settle();
            Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
            Assert.Equal(name, bench.Interactions.PopoverAutomationName);
            Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
            Assert.True(bench.WaitFor(landed, 10000), $"the refresh did not land once the keys left ({witness})");
            Assert.Empty(witness.Posts);
        }
        finally
        {
            menu.IsOpen = false;
        }
    }

    /// <summary>The palette opened over the popover from <paramref name="field"/>,
    /// inside its content: the refresh <paramref name="change"/> starts waits,
    /// the field is neither collapsed nor rebuilt behind the palette, the
    /// palette's Escape gives the keys back to the field, and the refresh lands
    /// once they leave for Close.</summary>
    private static void ARefreshWaitsWhileASurfaceIsOver(Bench bench, UIElement field, Action change, Func<bool> landed)
    {
        Assert.True(field.Focus(), "premise: the field refused the keys");
        bench.Settle();
        EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
        string name = bench.Interactions.PopoverAutomationName;
        bench.OpenThePalette();
        using var witness = new Witness(bench);
        var mark = bench.Mark();

        change();
        Assert.True(bench.WaitForTheRefresh(mark), $"premise: no refresh ran ({witness})");
        Assert.True(bench.Interactions.IsPopoverOpen, $"the popover closed under the palette ({witness})");
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);
        Assert.Equal(name, bench.Interactions.PopoverAutomationName);
        Assert.True(bench.Interactions.RefreshWaitsForTheKeysForTests, "the refresh is not waiting for the keys");

        bench.CloseThePalette();
        Assert.True(ReferenceEquals(field, Keyboard.FocusedElement), $"the palette's Escape left the keys on {bench.Where} ({witness})");
        Assert.True(field.IsVisible, $"the field that holds the keys was collapsed ({witness})");
        Assert.Empty(witness.Posts);

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(bench.WaitFor(landed, 10000), $"the refresh did not land once the keys left ({witness})");
    }

    /// <summary>Place: a context menu opened on the unavailable body.</summary>
    [Fact]
    public void ARefreshWaitsWhileTheKeysAreInAContextMenuOnTheUnavailableBody() => Run(bench =>
    {
        TextBox body = TheUnavailableBody(bench);
        ARefreshWaitsWhileAMenuOn(bench, body, () => TheTargetComesBack(bench), () => bench.Interactions.PopoverAutomationName == TheCard);
    });

    /// <summary>Place: a context menu opened on a nested card's text.</summary>
    [Fact]
    public void ARefreshWaitsWhileTheKeysAreInAContextMenuOnANestedCard() => Run(
        bench =>
        {
            TextBox box = TheNestedCardsText(TheNestedCardOpened(bench));
            ARefreshWaitsWhileAMenuOn(bench, box, () => TheTargetChanges(bench, "changed", NestingTargetText), () => TheChangeIsShown(bench, "changed"));
        },
        targetText: NestingTargetText);

    /// <summary>Place: a surface opened over the popover from the unavailable
    /// body.</summary>
    [Fact]
    public void ARefreshWaitsWhileTheKeysAreInASurfaceOverTheUnavailableBody() => Run(bench =>
    {
        TextBox body = TheUnavailableBody(bench);
        ARefreshWaitsWhileASurfaceIsOver(bench, body, () => TheTargetComesBack(bench), () => bench.Interactions.PopoverAutomationName == TheCard);
    });

    /// <summary>Place: a surface opened over the popover from a nested card's
    /// text.</summary>
    [Fact]
    public void ARefreshWaitsWhileTheKeysAreInASurfaceOverANestedCard() => Run(
        bench =>
        {
            TextBox box = TheNestedCardsText(TheNestedCardOpened(bench));
            ARefreshWaitsWhileASurfaceIsOver(bench, box, () => TheTargetChanges(bench, "changed", NestingTargetText), () => TheChangeIsShown(bench, "changed"));
        },
        targetText: NestingTargetText);

    /// <summary>Place: a citation's body, across a reload: the keys on the
    /// citation's text, another program writes the note, and the run reloads
    /// the tab; the citation is carried, with nothing said, and the keys stay
    /// on its body.</summary>
    [Fact]
    public void AReloadKeepsTheKeysOnACitationsBody() => Run(bench =>
    {
        bench.OpenThePopover("cite-close");
        Assert.True(bench.Close!.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)), "premise: Tab from Close went nowhere");
        bench.Settle();
        TextBox body = Assert.IsType<TextBox>(Keyboard.FocusedElement);
        Assert.Equal("Preview content", AutomationProperties.GetName(body));
        string name = bench.Interactions.PopoverAutomationName;
        EditorInteractionCoordinator before = bench.Interactions;
        using var witness = new Witness(bench);

        bench.Write("source.md", SourceText + "\nA line another program added.\n");
        bench.Rescan(RescanReason.Watcher);
        Assert.True(bench.Quiesce(), $"premise: the window never went quiet ({witness})");

        Assert.NotSame(before, bench.Interactions);
        AssertKept(bench, witness, body);
        Assert.Equal(name, bench.Interactions.PopoverAutomationName);
        Assert.Empty(witness.Posts);
    });

    /// <summary>Plan 47 CB-46 (#1955 comment 7562081049, point 1): the card's
    /// own view is no Tab stop. Tab from Open source lands on the card's header,
    /// the disclosure its title names, and Shift+Tab from the header goes back to
    /// Open source, with no unnamed stop between them. The view still takes the
    /// keys when asked, as the popover's landing needs (CB-38b).</summary>
    [Fact]
    public void TabFromOpenSourceLandsOnTheCardsHeader() => Run(bench =>
    {
        bench.OpenThePopover("open-source");
        Button open = Assert.IsType<Button>(bench.PlaceTheKeys("open-source"));
        var card = (EditorEmbedPreviewView)bench.Card();
        Expander disclosure = Assert.IsType<Expander>(card.Content);
        Assert.Equal(bench.Interactions.PopoverEmbedRoot?.Title, AutomationProperties.GetName(disclosure));

        Assert.True(open.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)), "premise: Tab from Open source went nowhere");
        bench.Settle();

        Assert.False(Keyboard.FocusedElement is EditorEmbedPreviewView, $"Tab from Open source rested on the card's unnamed view ({bench.Where})");
        var header = Assert.IsAssignableFrom<FrameworkElement>(Keyboard.FocusedElement);
        Assert.True(
            ReferenceEquals(disclosure, header) || ReferenceEquals(disclosure, header.TemplatedParent),
            $"Tab from Open source went to {bench.Where}, not the card's header");
        Assert.Same(FirstStopIn(card), header);

        Assert.True(header.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous)), "premise: Shift+Tab from the card's header went nowhere");
        bench.Settle();

        Assert.True(ReferenceEquals(open, Keyboard.FocusedElement), $"Shift+Tab from the card's header went to {bench.Where}, not Open source");
        Assert.True(card.Focus(), "the card's view refused the keys when asked");
        bench.Settle();

        Assert.True(ReferenceEquals(card, Keyboard.FocusedElement), $"the keys asked onto the card's view went to {bench.Where}");
    });

    // ---- The bench -----------------------------------------------------------------

    private static bool IsTheWatchersSentence(string post) =>
        post.StartsWith("Files refreshed", StringComparison.Ordinal);

    private static void AssertKept(Bench bench, Witness witness, object held, int focusChanges = 0)
    {
        Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the popover closed ({witness})");
        Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
        Assert.True(bench.KeysInPopover, $"the keys left the popover ({witness})");
        Assert.Equal(focusChanges, witness.FocusChanges);
        Assert.DoesNotContain(witness.Posts, IsTheWatchersSentence);
    }

    private static void Run(
        Action<Bench> fact,
        bool peer = false,
        bool targetTab = false,
        string note = "source.md",
        string targetText = TargetText,
        string sourceText = SourceText) => StaThread.RunPumped(
        () =>
        {
            using var bench = new Bench(peer, targetTab, note, targetText, sourceText);
            fact(bench);
        },
        TimeSpan.FromSeconds(150),
        "a CB-38c fact timed out");

    /// <summary>The shipped window opened on a fixture vault through the
    /// lifecycle's real open, with the note open in the editor and the window
    /// active. Every embed preview's resolve passes the workspace's worker seam,
    /// which counts it and, while <see cref="Parking"/> is set, parks it until
    /// released.</summary>
    private sealed class Bench : IDisposable
    {
        private readonly ManualResetEventSlim _parked = new(false);
        private readonly ManualResetEventSlim _release = new(false);
        private readonly ManualResetEventSlim _checkParked = new(false);
        private readonly ManualResetEventSlim _checkRelease = new(false);
        private readonly ManualResetEventSlim _linksParked = new(false);
        private readonly ManualResetEventSlim _linksRelease = new(false);
        private int _embedResolves;
        private bool _parkingChecks;
        private bool _failingChecks;
        private bool _parkingLinks;

        public Bench(bool peer, bool targetTab, string note, string targetText, string sourceText)
        {
            Note = note;
            Welcome = new WelcomeShell();
            Write("source.md", sourceText);
            Write("target.md", targetText);
            Write("inner.md", InnerText);
            Write("other.md", OtherText);
            Write("img-source.md", ImageSourceText);
            WritePicture(Colors.Firebrick);
            Welcome.ReleaseParks();
            Welcome.Lifecycle.OpenVaultCommand.Execute(null);
            Welcome.WaitForTheOpenToEnd();
            Assert.True(Lifecycle.IsVaultOpen, "premise: the vault did not open");
            Workspace = Lifecycle.Workspace ?? throw new Xunit.Sdk.XunitException("premise: no workspace");
            Workspace.InteractionBackgroundFaultForTests = kind =>
            {
                if (kind == EditorInteractionWorkerKind.EmbedPreview)
                {
                    _ = Interlocked.Increment(ref _embedResolves);
                    if (Volatile.Read(ref _parking))
                    {
                        _parked.Set();
                        _ = _release.Wait(Parks.Bound);
                    }
                }
                else if (kind == EditorInteractionWorkerKind.SourceCheck)
                {
                    if (Volatile.Read(ref _failingChecks))
                    {
                        return new InvalidOperationException("a source check that throws (CB-38c's D10)");
                    }

                    if (Volatile.Read(ref _parkingChecks))
                    {
                        _checkParked.Set();
                        _ = _checkRelease.Wait(Parks.Bound);
                    }
                }
                else if (kind == EditorInteractionWorkerKind.Artifact && Volatile.Read(ref _parkingLinks))
                {
                    _linksParked.Set();
                    _ = _linksRelease.Wait(Parks.Bound);
                }

                return null;
            };

            WindowActivation.ComeBack(Shell);
            Settle();
            if (targetTab)
            {
                Workspace.OpenPath("target.md", WorkspaceOpenTarget.NewTab);
                Settle();
                TargetTab = Workspace.ActiveGroup.ActiveTab;
            }

            Workspace.OpenPath(note, targetTab ? WorkspaceOpenTarget.NewTab : WorkspaceOpenTarget.CurrentTab);
            Settle();
            Tab = Workspace.ActiveGroup.ActiveTab ?? throw new Xunit.Sdk.XunitException($"premise: {note} has no tab");
            Assert.Equal(note, Tab.Path);
            WorkspaceGroupViewModel group = Workspace.ActiveGroup;
            if (peer)
            {
                Workspace.SplitRightCommand.Execute(null);
                Settle();
                Peer = Workspace.ActiveGroup.ActiveTab;
                Assert.NotSame(Tab, Peer);
                Assert.Equal("source.md", Peer!.Path);
                Workspace.Activate(group, Tab);
                Settle();
            }

            Assert.True(
                PumpedDispatcher.PumpUntil(() => !Lifecycle.IsRescanActive, TimeSpan.FromSeconds(20)),
                "premise: a rescan never ended after the open");
            Settle();
        }

        private bool _parking;

        public bool Parking
        {
            get => Volatile.Read(ref _parking);
            set => Volatile.Write(ref _parking, value);
        }

        public int EmbedResolves => Volatile.Read(ref _embedResolves);

        /// <summary>Open source's and Jump to source's check parks until
        /// <see cref="ReleaseTheChecks"/>.</summary>
        public bool ParkingChecks
        {
            get => Volatile.Read(ref _parkingChecks);
            set => Volatile.Write(ref _parkingChecks, value);
        }

        /// <summary>Open source's and Jump to source's check throws something
        /// other than a vault error.</summary>
        public bool FailingChecks
        {
            get => Volatile.Read(ref _failingChecks);
            set => Volatile.Write(ref _failingChecks, value);
        }

        public bool ACheckIsParked => _checkParked.IsSet;

        public void ReleaseTheChecks()
        {
            ParkingChecks = false;
            _checkRelease.Set();
        }

        /// <summary>The coordinator's read of the note's links parks until
        /// <see cref="ReleaseTheLinks"/> (CB-38c's C3-2).</summary>
        public bool ParkingLinks
        {
            get => Volatile.Read(ref _parkingLinks);
            set => Volatile.Write(ref _parkingLinks, value);
        }

        public bool LinksAreParked => _linksParked.IsSet;

        public void ReleaseTheLinks()
        {
            ParkingLinks = false;
            _linksRelease.Set();
        }

        /// <summary>Where the tab's coordinator stands now, so a later wait can
        /// ask whether a follow or a refresh has run since, on this coordinator
        /// or on one a reload put in its place.</summary>
        public (EditorInteractionCoordinator Coordinator, int Follows, int Refreshes, int Checks) Mark()
        {
            EditorInteractionCoordinator now = Interactions;
            return (now, now.FollowsSettledForTests, now.RefreshesSettledForTests, now.SourceChecksAnsweredForTests);
        }

        /// <summary>Waits until a follow has run since <paramref name="mark"/>
        /// and, unless a parked resolve holds one, the coordinator's workers
        /// have ended.</summary>
        public bool WaitForTheFollow(
            (EditorInteractionCoordinator Coordinator, int Follows, int Refreshes, int Checks) mark,
            int milliseconds = 15000,
            bool andTheWorkers = true) =>
            WaitFor(
                () => Tab.EditorInteractions is { } now
                    && now.FollowsSettledForTests > (ReferenceEquals(now, mark.Coordinator) ? mark.Follows : 0)
                    && (!andTheWorkers || now.LiveWorkersForTests == 0),
                milliseconds);

        /// <summary>Waits until a refresh's outcome has been handled since
        /// <paramref name="mark"/> (unchanged, moved, waiting for the keys, or
        /// shown) and the coordinator's workers have ended.</summary>
        public bool WaitForTheRefresh((EditorInteractionCoordinator Coordinator, int Follows, int Refreshes, int Checks) mark, int milliseconds = 15000) =>
            WaitFor(
                () => Tab.EditorInteractions is { } now
                    && now.RefreshesSettledForTests > (ReferenceEquals(now, mark.Coordinator) ? mark.Refreshes : 0)
                    && now.LiveWorkersForTests == 0,
                milliseconds);

        /// <summary>Waits until a press's check has been answered since
        /// <paramref name="mark"/>.</summary>
        public bool WaitForTheCheck((EditorInteractionCoordinator Coordinator, int Follows, int Refreshes, int Checks) mark, int milliseconds = 15000) =>
            WaitFor(
                () => Tab.EditorInteractions is { } now
                    && now.SourceChecksAnsweredForTests > (ReferenceEquals(now, mark.Coordinator) ? mark.Checks : 0),
                milliseconds);

        public WelcomeShell Welcome { get; }

        public MainWindow Shell => Welcome.Shell;

        public VaultLifecycleViewModel Lifecycle => Welcome.Lifecycle;

        public WorkspaceViewModel Workspace { get; }

        public WorkspaceTabViewModel Tab { get; }

        public WorkspaceTabViewModel? Peer { get; }

        public WorkspaceTabViewModel? TargetTab { get; }

        public string Note { get; }

        public EditorInteractionCoordinator Interactions =>
            Tab.EditorInteractions ?? throw new Xunit.Sdk.XunitException("the tab has no interactions");

        public VaultSession Session =>
            Lifecycle.SessionForTests ?? throw new Xunit.Sdk.XunitException("no session");

        public AccessibilityNotificationDispatcher Announcer =>
            AccessibilityNotificationDispatcher.GetAnnouncer(Shell) ?? throw new Xunit.Sdk.XunitException("no announcer");

        public SlateTextEditor Editor =>
            ShownShell.Descendants(Shell).OfType<SlateTextEditor>().First(editor => ReferenceEquals(editor.DataContext, Tab));

        public FrameworkElement? Layer =>
            ShownShell.Descendants(Shell).OfType<FrameworkElement>().FirstOrDefault(element =>
                AutomationProperties.GetAutomationId(element) == "EditorInteractionPopover" && ReferenceEquals(element.DataContext, Tab));

        public Button? Close => PopoverButton("EditorPopoverClose");

        public Button? OpenSource => PopoverButton("EditorPopoverOpenSource");

        public bool KeysInPopover =>
            Layer is { } layer && Keyboard.FocusedElement is DependencyObject keys && IsWithin(keys, layer);

        public string Where => Describe(Keyboard.FocusedElement);

        public string PathOf(string file) => Path.Combine(Welcome.VaultRoot, file);

        public void Write(string file, string text) => Rewrite(file, path => File.WriteAllText(path, text));

        /// <summary>Every file the bench writes goes through here. A file that
        /// is there already has its mtime moved past the one the last scan saw,
        /// so a rewrite of the same size is never hidden by the rescan's
        /// mtime-and-size short-circuit, which missed a quick same-size rewrite
        /// on a CI runner. RescanTests' writer does the same (AR-7). The move
        /// starts no run of its own: core's vault watcher is off in this
        /// process (VaultWatcherSwitch), and a sync-marker watch on the vault's
        /// root takes the write and the time into one debounce.</summary>
        private void Rewrite(string file, Action<string> write)
        {
            string path = PathOf(file);
            DateTime? before = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
            write(path);
            if (before is DateTime previous)
            {
                File.SetLastWriteTimeUtc(path, previous.AddSeconds(5));
            }
        }

        /// <summary>pic.png, 24 by 24 of one colour. Its pixels are set, not
        /// rendered: a desktop session that is disconnected renders nothing
        /// (RenderTargetBitmap gives every pixel zero there), so a rendered
        /// picture would be the same blank file in every colour.</summary>
        public void WritePicture(Color colour)
        {
            const int Side = 24;
            byte[] pixels = new byte[Side * Side * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = colour.B;
                pixels[i + 1] = colour.G;
                pixels[i + 2] = colour.R;
                pixels[i + 3] = colour.A;
            }

            var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(Side, Side, 96, 96, PixelFormats.Bgra32, null, pixels, Side * 4);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            Rewrite("pic.png", path =>
            {
                using FileStream stream = File.Create(path);
                encoder.Save(stream);
            });
        }

        public FrameworkElement Card() =>
            ShownShell.Descendants(Layer!).OfType<EditorEmbedPreviewView>().First(view => view.IsVisible);

        public TextBox CardText() =>
            ShownShell.Descendants(Layer!).OfType<TextBox>()
                .First(candidate => candidate.IsVisible && AutomationProperties.GetName(candidate) == "Embedded content");

        public bool HostSessionIsTheTabs() =>
            Layer is { } layer
            && ShownShell.Descendants(layer).OfType<EditorInteractionPopoverHost>().FirstOrDefault() is { } host
            && ReferenceEquals(host.InteractionSession, Tab.EditorInteractions);

        public void OpenThePopover(string keys)
        {
            switch (keys)
            {
                case "cite-close":
                    {
                        SlateTextEditor editor = Editor;
                        _ = editor.FocusInputOwner();
                        editor.Select(SourceText.IndexOf("[@doe]", StringComparison.Ordinal) + 2, 0);
                        Settle();
                        _ = Press(editor.TextArea, Key.Enter, ModifierKeys.Control);
                        Assert.True(
                            PumpedDispatcher.PumpUntil(() => Tab.EditorInteractions?.IsPopoverOpen == true && KeysInPopover, TimeSpan.FromSeconds(20)),
                            $"premise: Ctrl+Enter did not open the citation popover with the keys in it ({Where})");
                        break;
                    }

                case "hover-focus":
                case "hover-editor":
                    {
                        Assert.True(Editor.FocusInputOwner(), "premise: the editor refused the keys");
                        Settle();
                        int at = SourceText.IndexOf("[@doe]", StringComparison.Ordinal) + 2;
                        Assert.True(
                            PumpedDispatcher.PumpUntil(
                                () =>
                                {
                                    Interactions.HoverAt(at);
                                    return Interactions.IsPopoverOpen;
                                },
                                TimeSpan.FromSeconds(20)),
                            "premise: resting on the citation opened no popover");
                        break;
                    }

                case "loading-close":
                case "loading-body":
                    PressCtrlEOnTheEmbed();
                    Assert.True(
                        PumpedDispatcher.PumpUntil(
                            () => _parked.IsSet
                                && Tab.EditorInteractions?.IsPopoverOpen == true
                                && Close is { } close
                                && ReferenceEquals(Keyboard.FocusedElement, close),
                            TimeSpan.FromSeconds(30)),
                        $"premise: the loading popover never opened with the keys on Close ({Where})");
                    Assert.StartsWith("Loading", Interactions.PopoverTitle, StringComparison.Ordinal);
                    break;

                default:
                    PressCtrlEOnTheEmbed();
                    Assert.True(
                        PumpedDispatcher.PumpUntil(
                            () => Tab.EditorInteractions?.IsPopoverOpen == true
                                && !Interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal)
                                && Close is { } close
                                && ReferenceEquals(Keyboard.FocusedElement, close),
                            TimeSpan.FromSeconds(30)),
                        $"premise: Ctrl+E did not open the preview with the keys on its Close ({Where})");
                    break;
            }

            Settle();
        }

        /// <summary>Puts the keys where the fact names and returns the element
        /// that holds them.</summary>
        public object PlaceTheKeys(string keys)
        {
            switch (keys)
            {
                case "open-source":
                    Assert.True(OpenSource is { IsVisible: true } open && open.Focus(), "premise: Open source refused the keys");
                    break;

                case "body":
                    {
                        UIElement stop = FirstStopIn(Card()) ?? throw new Xunit.Sdk.XunitException("premise: the card has no stop");
                        Assert.True(stop.Focus(), "premise: the card's first stop refused the keys");
                        break;
                    }

                case "card-text":
                    Assert.True(CardText().Focus(), "premise: the card's content box refused the keys");
                    break;

                case "loading-body":
                    {
                        Assert.True(Close!.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)), "premise: Tab from Close went nowhere");
                        Settle();
                        TextBox body = Assert.IsType<TextBox>(Keyboard.FocusedElement);
                        Assert.Equal("Preview content", AutomationProperties.GetName(body));
                        break;
                    }

                case "out":
                    // Ctrl+Alt+Right from the popover's Close, a window chord that
                    // acts behind it (TR-7): the keys go to the right pane and the
                    // popover stays open (CB-38b's row 2).
                    _ = Press((UIElement)Keyboard.FocusedElement, Key.Right, ModifierKeys.Control | ModifierKeys.Alt);
                    break;

                case "hover-focus":
                    Assert.True(Close!.Focus(), "premise: the hovered popover's Close refused a programmatic focus");
                    break;
            }

            Settle();
            bool expectIn = keys is not ("out" or "hover-editor");
            Assert.True(expectIn == KeysInPopover, $"premise: the keys are on {Where} (expected in the popover: {expectIn})");
            Assert.True(Tab.EditorInteractions?.IsPopoverOpen == true, $"premise: placing the keys ({keys}) closed the popover");
            return Keyboard.FocusedElement ?? throw new Xunit.Sdk.XunitException("premise: nothing holds the keys");
        }

        /// <summary>Ctrl+Shift+P over the popover, waiting until the palette's
        /// query field holds the keys.</summary>
        public void OpenThePalette()
        {
            _ = Press((UIElement)Keyboard.FocusedElement, Key.P, ModifierKeys.Control | ModifierKeys.Shift);
            Assert.True(
                WaitFor(() => Lifecycle.Palette.IsOpen && !KeysInPopover && Keyboard.FocusedElement is TextBox, 10000),
                $"premise: the palette did not take the keys over the popover ({Where})");
        }

        /// <summary>The palette's Escape, waiting until the keys are back in the
        /// popover or 5 s have passed; the caller asserts where they are.</summary>
        public void CloseThePalette()
        {
            _ = Press((UIElement)Keyboard.FocusedElement, Key.Escape, ModifierKeys.None);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !Lifecycle.Palette.IsOpen, TimeSpan.FromSeconds(10)),
                "premise: the palette's Escape did not close it");
            _ = WaitFor(() => KeysInPopover, 5000);
        }

        public void Rescan(RescanReason reason)
        {
            Task run = Lifecycle.RescanAsync(reason);
            PumpedDispatcher.PumpUntilDrained(run, TimeSpan.FromSeconds(30));
            _ = PumpedDispatcher.PumpUntil(() => !Lifecycle.IsRescanActive, TimeSpan.FromSeconds(30));
            Settle();
        }

        /// <summary>The window goes away for 2.3 s, <paramref name="whileAway"/>
        /// runs, and it comes back; true when a run ran.</summary>
        public bool AwayAndBack(Action whileAway)
        {
            Task prior = Lifecycle.RescanCompletion;
            WindowActivation.GoAway(Shell);
            Settle();
            whileAway();
            // Away past ForegroundRescanRoute.MinimumAway (2 s), so the return
            // runs what waited.
            PumpFor(TimeSpan.FromMilliseconds(2300));
            WindowActivation.ComeBack(Shell);
            PumpedDispatcher.PumpUntilDrained(Lifecycle.RescanCompletion, TimeSpan.FromSeconds(30));
            _ = PumpedDispatcher.PumpUntil(() => !Lifecycle.IsRescanActive, TimeSpan.FromSeconds(30));
            Settle();
            return !ReferenceEquals(prior, Lifecycle.RescanCompletion);
        }

        public void ReleaseTheResolves()
        {
            Parking = false;
            _release.Set();
        }

        /// <summary>The key's preview and down events on <paramref name="target"/>
        /// with <paramref name="modifiers"/> held; the window settles after,
        /// unless <paramref name="settle"/> is false (a key raised inside a
        /// queued dispatcher operation).</summary>
        public bool Press(UIElement target, Key key, ModifierKeys modifiers, bool settle = true)
        {
            bool handled = false;
            CommandPaletteTests.ThreadModifiers.Hold(modifiers, () =>
            {
                PresentationSource source = PresentationSource.FromVisual(target)!;
                var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                target.RaiseEvent(preview);
                handled = preview.Handled;
                if (!handled)
                {
                    var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent };
                    target.RaiseEvent(down);
                    handled = down.Handled;
                }
            });
            if (settle)
            {
                Settle();
            }

            return handled;
        }

        public void Settle()
        {
            for (int turn = 0; turn < 3; turn++)
            {
                Shell.UpdateLayout();
                PumpedDispatcher.Drain();
            }
        }

        /// <summary>A fixed pump, kept for the two places where the time is the
        /// scenario (a cooldown and the time away); TestWaitCensus reads each
        /// call by this name.</summary>
        public void PumpFor(TimeSpan span)
        {
            _ = PumpedDispatcher.PumpUntil(() => false, span);
            Settle();
        }

        /// <summary>Waits until no run is active and the tab's coordinator is
        /// idle (no worker, no cache load, no math refresh), with what they
        /// posted drained. The read is taken again after the drain, since a
        /// drained publication can start a follow.</summary>
        public bool Quiesce()
        {
            for (int round = 0; round < 5; round++)
            {
                if (!PumpedDispatcher.PumpUntil(IsIdle, TimeSpan.FromSeconds(15)))
                {
                    return false;
                }

                Settle();
                if (IsIdle())
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsIdle() =>
            !Lifecycle.IsRescanActive && (Tab.EditorInteractions is not { } now || now.IsBackgroundIdle);

        public bool WaitFor(Func<bool> condition, int milliseconds)
        {
            bool met = PumpedDispatcher.PumpUntil(condition, TimeSpan.FromMilliseconds(milliseconds));
            Settle();
            return met && condition();
        }

        public void Dispose()
        {
            ReleaseTheResolves();
            ReleaseTheChecks();
            ReleaseTheLinks();
            // A dirty tab would put the unsaved-changes box up at the window's
            // close and hold the fact until its timeout: each is reloaded from
            // disk first.
            foreach (WorkspaceTabViewModel dirty in Workspace.Groups.SelectMany(group => group.Tabs).Where(tab => tab.IsDirty && !tab.IsMissingFromDisk).ToList())
            {
                dirty.ReplaceItem(dirty.Item);
            }

            Settle();
            Workspace.InteractionBackgroundFaultForTests = null;
            // The gates are released above and left to the collector: a parked
            // worker may still be waking on one (TestWaitCensus).
            Welcome.Dispose();
        }

        private void PressCtrlEOnTheEmbed() =>
            PressCtrlEAt(Note == "img-source.md" ? "![[pic" : "![[target");

        /// <summary>A real Ctrl+E with the caret inside the first embed the note
        /// spells as <paramref name="embed"/>, or the last when
        /// <paramref name="last"/>.</summary>
        public void PressCtrlEAt(string embed, bool last = false)
        {
            SlateTextEditor editor = Editor;
            _ = editor.FocusInputOwner();
            int at = last ? Tab.Text.LastIndexOf(embed, StringComparison.Ordinal) : Tab.Text.IndexOf(embed, StringComparison.Ordinal);
            Assert.True(at >= 0, $"premise: the note has no {embed}");
            editor.Select(at + 4, 0);
            Settle();
            _ = Press(editor.TextArea, Key.E, ModifierKeys.Control);
        }

        /// <summary>Ctrl+E on <paramref name="embed"/>, waiting for its card with
        /// the keys on Close.</summary>
        public void OpenThePopoverAt(string embed, bool last = false)
        {
            PressCtrlEAt(embed, last);
            Assert.True(
                PumpedDispatcher.PumpUntil(
                    () => Tab.EditorInteractions?.IsPopoverOpen == true
                        && !Interactions.PopoverTitle.StartsWith("Loading", StringComparison.Ordinal)
                        && Close is { } close
                        && ReferenceEquals(Keyboard.FocusedElement, close),
                    TimeSpan.FromSeconds(30)),
                $"premise: Ctrl+E on {embed} did not open the preview with the keys on its Close ({Where})");
            Settle();
        }

        /// <summary>The main menu, which CB-38b turns off while the keys are in
        /// the popover: the window's own field, never a lookup that can miss it
        /// (E9; the menu sets no automation id).</summary>
        public Menu MainMenu => Shell.MainMenu;

        private Button? PopoverButton(string automationId) => Layer is { } layer
            ? ShownShell.Descendants(layer).OfType<Button>().FirstOrDefault(button => AutomationProperties.GetAutomationId(button) == automationId)
            : null;
    }

    /// <summary>What happened from the route's start: each keyboard focus change
    /// in the shell, each line the window posted, each answer the lifecycle's
    /// modal read gave, and each time the popover's layer was hidden.</summary>
    private sealed class Witness : IDisposable
    {
        private readonly Bench _bench;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly AccessibilityNotificationDispatcher _announcer;
        private readonly Action<RenderedAnnouncement>? _priorPosted;
        private readonly Func<bool>? _priorModal;
        private readonly KeyboardFocusChangedEventHandler _focus;
        private readonly FrameworkElement? _layer;
        private readonly Menu _menu;
        private readonly List<string> _lines = [];

        public Witness(Bench bench)
        {
            _bench = bench;
            _announcer = bench.Announcer;
            _priorPosted = _announcer.PostedForTests;
            _announcer.PostedForTests = rendered =>
            {
                _priorPosted?.Invoke(rendered);
                Posts.Add(rendered.Text);
                Mark($"posted [{rendered.Priority}] '{rendered.Text}'");
            };
            _priorModal = bench.Lifecycle.ModalSurfaceOpen;
            Func<bool>? prior = _priorModal;
            bench.Lifecycle.ModalSurfaceOpen = () =>
            {
                bool answer = prior?.Invoke() == true;
                ModalAnswers.Add(answer);
                Mark($"the modal read answered {answer}");
                return answer;
            };
            _focus = (_, e) =>
            {
                FocusChanges++;
                Mark($"the keys to {Describe(e.NewFocus)}");
            };
            Keyboard.AddGotKeyboardFocusHandler(bench.Shell, _focus);
            _layer = bench.Layer;
            if (_layer is not null)
            {
                _layer.IsVisibleChanged += Layer_IsVisibleChanged;
            }

            _menu = bench.MainMenu;
            _menu.IsEnabledChanged += Menu_IsEnabledChanged;
            bench.Tab.PropertyChanged += Tab_PropertyChanged;
        }

        public int FocusChanges { get; private set; }

        public int LayerHides { get; private set; }

        public int MenuTurnedOn { get; private set; }

        public List<string> Posts { get; } = [];

        public List<bool> ModalAnswers { get; } = [];

        public override string ToString() => string.Join(" | ", _lines);

        public void Dispose()
        {
            _announcer.PostedForTests = _priorPosted;
            _bench.Lifecycle.ModalSurfaceOpen = _priorModal;
            Keyboard.RemoveGotKeyboardFocusHandler(_bench.Shell, _focus);
            if (_layer is not null)
            {
                _layer.IsVisibleChanged -= Layer_IsVisibleChanged;
            }

            _menu.IsEnabledChanged -= Menu_IsEnabledChanged;
            _bench.Tab.PropertyChanged -= Tab_PropertyChanged;
        }

        private void Mark(string what) => _lines.Add($"{_clock.ElapsedMilliseconds} ms {what}");

        private void Menu_IsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is true)
            {
                MenuTurnedOn++;
                Mark("the main menu turned on");
            }
        }

        private void Layer_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false)
            {
                LayerHides++;
                Mark("the popover's layer was hidden");
            }
        }

        private void Tab_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(WorkspaceTabViewModel.EditorInteractions))
            {
                Mark($"the tab's coordinator was replaced (open {_bench.Tab.EditorInteractions?.IsPopoverOpen})");
            }
        }
    }

    /// <summary>The popover's picture by its pixels: the image on the card, else
    /// the popover's own.</summary>
    private static string PictureOf(EditorInteractionCoordinator interactions)
    {
        ImageSource? image = interactions.PopoverEmbedRoot is { } root ? FirstImage(root) : interactions.PopoverImage;
        if (image is not System.Windows.Media.Imaging.BitmapSource bitmap)
        {
            return image is null ? "none" : image.GetType().Name;
        }

        int stride = ((bitmap.PixelWidth * bitmap.Format.BitsPerPixel) + 7) / 8;
        byte[] pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels));
    }

    private static ImageSource? FirstImage(EditorEmbedPreviewNode node) =>
        node.Image ?? node.Parts.Select(part => part.Nested is { } nested ? FirstImage(nested) : null).FirstOrDefault(image => image is not null);

    private static string CardText(EditorEmbedPreviewNode? node) =>
        node is null
            ? string.Empty
            : string.Join(" ", node.Parts.Select(part => part.Text ?? CardText(part.Nested)));

    private static UIElement? FirstStopIn(DependencyObject root) =>
        ShownShell.Descendants(root).OfType<UIElement>().FirstOrDefault(element =>
            element.Focusable && element.IsVisible && element.IsEnabled && KeyboardNavigation.GetIsTabStop(element));

    private static bool IsWithin(DependencyObject node, DependencyObject zone)
    {
        for (DependencyObject? at = node; at is not null;
            at = at is ContextMenu { PlacementTarget: { } target } ? target : at is Visual ? VisualTreeHelper.GetParent(at) ?? LogicalTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, zone))
            {
                return true;
            }
        }

        return false;
    }

    private static string Describe(object? element) => element switch
    {
        null => "nothing",
        FrameworkElement framework => framework.GetType().Name
            + (AutomationProperties.GetAutomationId(framework) is { Length: > 0 } id ? $" ({id})" : string.Empty)
            + (AutomationProperties.GetName(framework) is { Length: > 0 } name ? $" '{(name.Length > 60 ? name[..60] + "..." : name)}'" : string.Empty),
        _ => element.GetType().Name,
    };
}
