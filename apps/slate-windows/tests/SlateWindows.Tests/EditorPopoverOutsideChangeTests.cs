// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
        bench.Wait(1200);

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
            // Past the open scan's cooldown, so the run is not skipped.
            bench.Wait(5200);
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
        bench.Wait(1200);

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
        bench.Wait(800);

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
        bench.Wait(1200);

        EditorInteractionCoordinator after = bench.Interactions;
        Assert.NotSame(before, after);
        Assert.True(before.IsDisposed, "premise: the replaced coordinator was not disposed");
        Assert.True(after.IsPopoverOpen, $"the reload did not carry the popover ({witness})");
        Assert.True(bench.HostSessionIsTheTabs(), "the popover's host does not hold the tab's new session");
        Assert.Equal(0, witness.LayerHides);
        Assert.Equal(name, after.PopoverAutomationName);
        Assert.DoesNotContain(witness.Posts, IsTheWatchersSentence);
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
        bench.Wait(1200);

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
        bench.Wait(800);
        Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the deletion closed the popover ({witness})");
        Assert.True(bench.Tab.IsMissingFromDisk, "premise: the tab is not marked missing");
        EditorInteractionCoordinator before = bench.Interactions;

        bench.Write("source.md", SourceText);
        bench.Rescan(RescanReason.Watcher);
        bench.Wait(1200);

        Assert.False(bench.Tab.IsMissingFromDisk, "premise: the run did not re-seat the tab");
        Assert.NotSame(before, bench.Interactions);
        Assert.Equal(0, witness.LayerHides);
        AssertKept(bench, witness, held);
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
        bench.Wait(800);
        Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the deletion closed the popover ({witness})");
        EditorInteractionCoordinator before = bench.Interactions;

        bench.Write("source.md", SourceText);
        bench.Workspace.ReseatMissingTabs();
        bench.Wait(1200);

        Assert.False(bench.Tab.IsMissingFromDisk, "premise: the funnel's re-seat did not re-seat the tab");
        Assert.NotSame(before, bench.Interactions);
        Assert.Equal(0, witness.LayerHides);
        AssertKept(bench, witness, held);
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

            bench.Settle();
            bench.Wait(1200);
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
            bench.Wait(1200);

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
        bench.Wait(1200);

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
        bench.Wait(800);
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
        bench.Wait(1200);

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
        bench.Wait(1200);

        AssertKept(bench, witness, held);
        Assert.Contains(
            "Task toggled on disk, but the editor no longer matches it. Reopen the note before editing.",
            witness.Posts);
    });

    // ---- F8: a preview still loading -----------------------------------------------

    /// <summary>F8: a preview still loading when the change lands is asked for
    /// again from the embed as the note has it now; it resolves, its sentence
    /// is said once, and the keys stay on Close, or, from the loading body,
    /// land on the card's first stop.</summary>
    [Theory]
    [InlineData("watcher", "loading-close")]
    [InlineData("watcher", "loading-body")]
    [InlineData("reload", "loading-close")]
    public void ALoadingPreviewIsAskedForAgain(string route, string keys) => Run(bench =>
    {
        bench.Parking = true;
        bench.OpenThePopover(keys);
        object held = bench.PlaceTheKeys(keys);
        using var witness = new Witness(bench);

        if (route == "reload")
        {
            bench.Write("source.md", SourceText + "\nA line another program added.\n");
        }

        bench.Rescan(RescanReason.Watcher);
        bench.Wait(1200);
        Assert.True(bench.Tab.EditorInteractions?.IsPopoverOpen == true, $"the loading popover closed ({witness})");
        Assert.True(ReferenceEquals(held, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");

        bench.ReleaseTheResolves();
        Assert.True(
            bench.WaitFor(() => bench.Interactions.PopoverAutomationName == TheCard, 20000),
            $"the preview never resolved: '{bench.Interactions.PopoverTitle}' ({witness})");
        bench.Wait(600);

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
    });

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

        bench.Write("source.md", SourceText.Replace("![[target#Destination]]\n\n", string.Empty, StringComparison.Ordinal));
        bench.Rescan(RescanReason.Watcher);
        bench.Wait(1500);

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
        bench.Wait(1200);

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
        bench.Wait(300);
        AssertKept(bench, witness, held);
        Assert.Empty(witness.Posts);
    });

    /// <summary>F16: the keys inside the card when its section changes: the card
    /// is not rebuilt under them; once they leave it for Close, it
    /// follows.</summary>
    [Fact]
    public void ACardRefreshWaitsForTheKeysToLeaveTheCard() => Run(bench =>
    {
        bench.OpenThePopover("card-text");
        object held = bench.PlaceTheKeys("card-text");
        EditorEmbedPreviewNode? root = bench.Interactions.PopoverEmbedRoot;
        using var witness = new Witness(bench);

        bench.Write("target.md", TargetText.Replace("Section body.", "Section body, changed by another program.", StringComparison.Ordinal));
        bench.Rescan(RescanReason.Watcher);
        bench.Wait(1500);

        AssertKept(bench, witness, held);
        Assert.Same(root, bench.Interactions.PopoverEmbedRoot);

        Assert.True(bench.Close!.Focus(), "premise: Close refused the keys");
        Assert.True(
            bench.WaitFor(() => CardText(bench.Interactions.PopoverEmbedRoot).Contains("changed by another program", StringComparison.Ordinal), 10000),
            $"the card did not follow once the keys left it ({witness})");
        Assert.True(ReferenceEquals(bench.Close, Keyboard.FocusedElement), $"the keys moved to {bench.Where} ({witness})");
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
        bench.Wait(300);
        AssertKept(bench, witness, held);
        Assert.True(bench.Interactions.CanOpenPopoverSource, "Open source went off under the keys");
        Assert.Empty(witness.Posts);

        bench.Interactions.OpenPopoverSourceCommand.Execute(null);
        bench.Wait(1000);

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
        bench.Interactions.OpenPopoverSourceCommand.Execute(null);
        bench.Wait(1000);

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
            jump.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, jump));
            bench.Wait(1000);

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

        bench.Write("other.md", OtherText + "\nChanged by another program.\n");
        bench.Rescan(RescanReason.Watcher);
        bench.Wait(1500);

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
        string targetText = TargetText) => StaThread.RunPumped(
        () =>
        {
            using var bench = new Bench(peer, targetTab, note, targetText);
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
        private int _embedResolves;

        public Bench(bool peer, bool targetTab, string note, string targetText)
        {
            Note = note;
            Welcome = new WelcomeShell();
            Write("source.md", SourceText);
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
                        _ = _release.Wait(TimeSpan.FromSeconds(30));
                    }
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

        public void Write(string file, string text) => File.WriteAllText(PathOf(file), text);

        /// <summary>pic.png, 24 by 24 of one colour.</summary>
        public void WritePicture(Color colour)
        {
            var visual = new DrawingVisual();
            using (DrawingContext context = visual.RenderOpen())
            {
                context.DrawRectangle(new SolidColorBrush(colour), null, new Rect(0, 0, 24, 24));
            }

            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(24, 24, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using FileStream stream = File.Create(PathOf("pic.png"));
            encoder.Save(stream);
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

        public void OpenThePalette()
        {
            _ = Press((UIElement)Keyboard.FocusedElement, Key.P, ModifierKeys.Control | ModifierKeys.Shift);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Lifecycle.Palette.IsOpen && !KeysInPopover, TimeSpan.FromSeconds(10)),
                $"premise: the palette did not open over the popover ({Where})");
            Wait(300);
        }

        public void CloseThePalette()
        {
            _ = Press((UIElement)Keyboard.FocusedElement, Key.Escape, ModifierKeys.None);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !Lifecycle.Palette.IsOpen, TimeSpan.FromSeconds(10)),
                "premise: the palette's Escape did not close it");
            Wait(500);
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
            Wait(2300);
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

        public bool Press(UIElement target, Key key, ModifierKeys modifiers)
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
            Settle();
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

        public void Wait(int milliseconds)
        {
            _ = PumpedDispatcher.PumpUntil(() => false, TimeSpan.FromMilliseconds(milliseconds));
            Settle();
        }

        public bool WaitFor(Func<bool> condition, int milliseconds)
        {
            bool met = PumpedDispatcher.PumpUntil(condition, TimeSpan.FromMilliseconds(milliseconds));
            Settle();
            return met && condition();
        }

        public void Dispose()
        {
            ReleaseTheResolves();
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

        private void PressCtrlEOnTheEmbed()
        {
            SlateTextEditor editor = Editor;
            _ = editor.FocusInputOwner();
            editor.Select(Note == "img-source.md"
                ? ImageSourceText.IndexOf("![[pic", StringComparison.Ordinal) + 4
                : SourceText.IndexOf("![[target", StringComparison.Ordinal) + 4, 0);
            Settle();
            _ = Press(editor.TextArea, Key.E, ModifierKeys.Control);
        }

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

            bench.Tab.PropertyChanged += Tab_PropertyChanged;
        }

        public int FocusChanges { get; private set; }

        public int LayerHides { get; private set; }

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

            _bench.Tab.PropertyChanged -= Tab_PropertyChanged;
        }

        private void Mark(string what) => _lines.Add($"{_clock.ElapsedMilliseconds} ms {what}");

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
