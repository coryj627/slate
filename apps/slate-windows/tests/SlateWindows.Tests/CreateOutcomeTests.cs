// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.RegularExpressions;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// #1123: core's typed create outcome, consumed. A create-if-absent write
/// that lands its bytes and then fails to index is a LANDED create —
/// the file is real and readable (core serves reads from disk) and the
/// next scan indexes it. Before this, every host caller saw one
/// <c>VaultException</c> for both "refused before publish" and "failed
/// after publish", re-presented a committed file as "nothing was
/// written", and advanced the unique-name sequence into a duplicate.
/// The <c>SLATE_TEST_FAULT_AFTER_WRITE</c> seam (a path substring)
/// trips the post-publish arm deterministically.
/// </summary>
public sealed class CreateOutcomeTests
{
    [Fact]
    public void TheReportingCreateSeparatesTheLandedArmFromARefusal()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "create-outcome-arms");
        File.WriteAllText(Path.Combine(fixture.Root, "taken.md"), "occupied\n");
        using VaultSession session = OpenScanned(fixture.Root);

        // Committed: no caveat.
        Assert.Null(CreateOutcomes.CreateReporting(session, "fresh.md", "hello\n", "fresh.md"));
        Assert.Equal("hello\n", File.ReadAllText(Path.Combine(fixture.Root, "fresh.md")));

        // Refused: the typed exception, nothing written — the
        // unique-name advance signal keeps working.
        Assert.Throws<VaultException.DestinationExists>(
            () => CreateOutcomes.CreateReporting(session, "taken.md", "clobber?\n", "taken.md"));
        Assert.Equal("occupied\n", File.ReadAllText(Path.Combine(fixture.Root, "taken.md")));

        // Landed but unindexed: the caveat, the bytes on disk, readable,
        // and a retry is a refusal (the disk gate) — never a duplicate.
        string? caveat;
        using (EnvFaultLock.Acquire())
        {
            Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", "landed-outcome");
            try
            {
                caveat = CreateOutcomes.CreateReporting(
                    session, "landed-outcome.md", "landed\n", "landed-outcome.md");
            }
            finally
            {
                Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", null);
            }
        }

        // Plan 47 CB-14 (#1395): core's caveat closes the post-publish reason
        // before its next sentence.
        Assert.Equal(
            "landed-outcome.md was written but not indexed: invalid argument: test fault: injected "
            + "failure after write, before index commit. It will appear in listings after the next "
            + "scan; do not recreate it.",
            caveat);
        Assert.Equal("landed\n", File.ReadAllText(Path.Combine(fixture.Root, "landed-outcome.md")));
        Assert.Equal("landed\n", session.ReadText("landed-outcome.md"));
        Assert.Throws<VaultException.DestinationExists>(
            () => CreateOutcomes.CreateReporting(session, "landed-outcome.md", "retry\n", "x"));
    }

    /// <summary>#1140 (owner decision D9): the caveat is core's
    /// <c>CreatePublishedUnindexed</c> event, rendered (its reason closed
    /// once since plan 47 CB-14, #1395), core's medium priority, and no
    /// shell source spells the sentence any more.
    /// The mac twin is <c>A11yCorpusCensusTests
    /// .testTheUnindexedCreateCaveatRowIsConsumedByMacAndWindows</c>.</summary>
    [Fact]
    public void TheCaveatIsCoresRenderedCreatePublishedUnindexedEvent()
    {
        RenderedAnnouncement rendered = SlateUniffiMethods.A11yRender(
            new A11yEvent.CreatePublishedUnindexed(Name: "landed.md", Reason: "the index is locked."));
        Assert.Equal(
            "landed.md was written but not indexed: the index is locked. "
            + "It will appear in listings after the next scan; do not recreate it.",
            rendered.Text);
        Assert.Equal(A11yPriority.Medium, rendered.Priority);
        Assert.Equal(
            rendered.Text,
            CreateOutcomes.PublishedUnindexedCaveat("landed.md", "the index is locked."));

        string root = SourceText.ShellSourceRoot();
        string[] spelling = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains(
                $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
            .Where(file => File.ReadAllText(file).Contains(
                "was written but not indexed", StringComparison.Ordinal))
            .Select(file => Path.GetFileName(file))
            .ToArray();
        Assert.True(
            spelling.Length == 0,
            "the caveat is core's; these shell sources spell it: " + string.Join(", ", spelling));
    }

    /// <summary>Every funnel names the LEAF in its caveat, never a
    /// vault-relative path (codoki on #1123): the folder-note flow is
    /// the one whose natural handle is a path, so it is the one that
    /// could drift. A funnel that takes the caveat as core's event
    /// (<c>CreateOutcomes.CreateReportingEvent</c>, plan 47 PR 46-62) is
    /// read the same way.</summary>
    [Fact]
    public void EveryFunnelPassesALeafNameToTheCaveat()
    {
        string root = SourceText.ShellSourceRoot();
        var offenders = new List<string>();
        foreach (string file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            {
                continue;
            }

            string text = File.ReadAllText(file);
            int at = 0;
            while ((at = text.IndexOf("CreateOutcomes.CreateReporting", at, StringComparison.Ordinal)) >= 0)
            {
                int end = text.IndexOf(';', at);
                string call = text[at..(end < 0 ? text.Length : end)];
                // The last argument is the display name; every call must
                // derive it from a leaf (GetFileName / LeafName / a
                // literal file name), never hand over a raw path
                // variable that could carry directories.
                bool leaf = call.Contains("GetFileName(", StringComparison.Ordinal)
                    || call.Contains("LeafName(", StringComparison.Ordinal)
                    || call.Contains("attempted", StringComparison.Ordinal)
                    || call.Contains("\".md\"", StringComparison.Ordinal);
                if (!leaf)
                {
                    offenders.Add($"{Path.GetFileName(file)}: {call.Split('\n')[0].Trim()}");
                }

                at = end < 0 ? text.Length : end;
            }
        }

        Assert.True(
            offenders.Count == 0,
            "CreateReporting callers must pass a LEAF display name: "
            + string.Join(" | ", offenders));
    }

    /// <summary>Every create funnel in the shell consumes the typed
    /// outcome: the one-error <c>CreateExclusive(</c> call has no
    /// production caller left (the bytes sibling <c>CreateExclusiveBytes</c>
    /// is a different primitive and keeps its shape).</summary>
    [Fact]
    public void NoProductionCallerUsesTheOneErrorCreateShape()
    {
        string root = SourceText.ShellSourceRoot();
        var regex = new Regex(@"\.CreateExclusive\(", RegexOptions.Compiled);
        var offenders = new List<string>();
        foreach (string file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (regex.IsMatch(lines[i]))
                {
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1}");
                }
            }
        }

        Assert.True(
            offenders.Count == 0,
            "production callers of the one-error CreateExclusive( — route them through "
            + "CreateOutcomes.CreateReporting (#1123): " + string.Join(", ", offenders));
    }

    private static VaultSession OpenScanned(string root)
    {
        VaultSession session = VaultSession.OpenFilesystem(root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        return session;
    }
}
