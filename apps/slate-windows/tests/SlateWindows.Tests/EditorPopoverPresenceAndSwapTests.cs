// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Data;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-38b (#1665, the owner's CD27): what the editor popover's own
/// host does for the modal surface. It says when it appears, when it goes and
/// when its session changes (Design 4), so the window can follow a popover the
/// keys are in, including one whose session a reload replaced while the old
/// session still says it is open.
/// </summary>
public sealed class EditorPopoverPresenceAndSwapTests
{
    private const string SourceText =
        "# Source\n\nPlain prose here.\n\n![[target#Destination]]\n\nA citation [@doe] here.\n";

    private const string TargetText = "# Lead\n\n## Destination\n\nSection body.\n";

    // ---- The presence event (Design 4) ------------------------------------------

    /// <summary>In the shipped shell: the host is heard when the popover opens,
    /// when it closes, and when a reload replaces the tab's session while it is
    /// open. Each time, what the host reads at the event is already the new
    /// state.</summary>
    [Fact]
    public void TheHostIsHeardWhenThePopoverOpensClosesAndItsSessionIsReplaced() => RunSta(() =>
    {
        using var host = new ShownShell(("source.md", SourceText), ("target.md", TargetText));
        host.Workspace.OpenPath("source.md");
        host.Settle();
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        EditorInteractionCoordinator interactions = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
        EditorInteractionPopoverHost popover = PopoverHost(host);
        Assert.False(popover.IsVisible, "premise: the popover was drawn before it opened");
        var heard = new List<(bool Visible, EditorInteractionCoordinator? Session)>();
        void Heard(object? sender, EventArgs e)
        {
            if (ReferenceEquals(sender, popover))
            {
                heard.Add((popover.IsVisible, popover.InteractionSession));
            }
        }

        EditorInteractionPopoverHost.PresenceChanged += Heard;
        try
        {
            OpenWithoutTheKeys(interactions);
            host.Settle();
            Assert.True(popover.IsVisible, "premise: the open popover is not drawn");
            Assert.True(heard.Count > 0, "the host said nothing when the popover opened");
            Assert.Equal((true, interactions), heard[^1]);

            heard.Clear();
            interactions.ClosePopoverCommand.Execute(null);
            host.Settle();
            Assert.False(popover.IsVisible, "premise: the closed popover is still drawn");
            Assert.True(heard.Count > 0, "the host said nothing when the popover closed");
            Assert.Equal((false, interactions), heard[^1]);

            OpenWithoutTheKeys(interactions);
            host.Settle();
            heard.Clear();
            tab.ReplaceItem(tab.Item);
            host.Settle();
            EditorInteractionCoordinator after = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
            Assert.NotSame(interactions, after);
            Assert.True(interactions.IsPopoverOpen, "premise: the replaced session no longer says it is open");
            Assert.Same(after, popover.InteractionSession);
            Assert.False(popover.IsVisible, "the replaced session's popover is still drawn");
            Assert.True(heard.Count > 0, "the host said nothing when a reload replaced its session");
            Assert.Equal((false, after), heard[^1]);
        }
        finally
        {
            EditorInteractionPopoverHost.PresenceChanged -= Heard;
        }
    });

    /// <summary>With no window, so nothing about the host is drawn and its
    /// visibility never changes: a reload replaces the session of a tab whose
    /// popover is open, the old session still says it is open, and the host is
    /// heard with the new session. Only the session's own change says so.</summary>
    [Fact]
    public void TheHostIsHeardWhenAReloadReplacesTheSessionOfAnOpenPopover() => RunSta(() =>
    {
        using var vault = new BareVault();
        using WorkspaceTabViewModel tab = vault.Tab();
        EditorInteractionCoordinator before = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
        var popover = new EditorInteractionPopoverHost { DataContext = tab };
        _ = popover.SetBinding(
            EditorInteractionPopoverHost.InteractionSessionProperty,
            new Binding(nameof(WorkspaceTabViewModel.EditorInteractions)));
        Assert.Same(before, popover.InteractionSession);
        OpenWithoutTheKeys(before);
        var heard = new List<EditorInteractionCoordinator?>();
        void Heard(object? sender, EventArgs e)
        {
            if (ReferenceEquals(sender, popover))
            {
                heard.Add(popover.InteractionSession);
            }
        }

        EditorInteractionPopoverHost.PresenceChanged += Heard;
        try
        {
            tab.ReplaceItem(tab.Item);
        }
        finally
        {
            EditorInteractionPopoverHost.PresenceChanged -= Heard;
        }

        EditorInteractionCoordinator after = Assert.IsType<EditorInteractionCoordinator>(tab.EditorInteractions);
        Assert.NotSame(before, after);
        Assert.True(before.IsPopoverOpen, "premise: the replaced session no longer says it is open");
        Assert.False(popover.IsVisible, "premise: a host with no window is drawn");
        Assert.Same(after, popover.InteractionSession);
        Assert.True(heard.Count > 0, "the host said nothing when a reload replaced its session");
        Assert.Same(after, heard[^1]);
    });

    // ---- Support ----------------------------------------------------------------

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "the editor popover presence and swap fact timed out.");

    /// <summary>The popover opened as a pointer's preview opens it, with no focus
    /// request: an unavailable embed's card, through the presenter the resolve
    /// uses.</summary>
    private static void OpenWithoutTheKeys(EditorInteractionCoordinator interactions)
    {
        interactions.PresentUnavailableEmbedForTests("target", 5, new EmbedUnresolvedReason.TargetNotFound("target"));
        Assert.True(interactions.IsPopoverOpen, "premise: the popover did not open");
    }

    /// <summary>The shell's one popover host: one group, one tab shown.</summary>
    private static EditorInteractionPopoverHost PopoverHost(ShownShell host)
    {
        EditorInteractionPopoverHost[] hosts = [.. ShownShell.Descendants(host.Shell).OfType<EditorInteractionPopoverHost>()];
        return Assert.Single(hosts);
    }

    /// <summary>A vault on disk, a bare session over it and a Markdown tab on
    /// its note that starts no background work of its own.</summary>
    private sealed class BareVault : IDisposable
    {
        private readonly FixtureVault _fixture = FixtureVault.Create(0, "editor-popover-presence");

        public BareVault()
        {
            File.WriteAllText(Path.Combine(_fixture.Root, "source.md"), SourceText);
            File.WriteAllText(Path.Combine(_fixture.Root, "target.md"), TargetText);
            Session = VaultSession.OpenFilesystem(_fixture.Root);
            using var cancel = new CancelToken();
            Session.ScanInitial(cancel);
        }

        public VaultSession Session { get; }

        public WorkspaceTabViewModel Tab() =>
            new(
                Session,
                new WorkspaceTabState(Guid.NewGuid(), new WorkspaceItemState(WorkspaceItemKind.Markdown, "source.md")),
                navigate: _ => { },
                activateTag: _ => { },
                announce: _ => { },
                startInteractionBackgroundWork: false);

        public void Dispose()
        {
            Session.Dispose();
            _fixture.Dispose();
        }
    }
}
