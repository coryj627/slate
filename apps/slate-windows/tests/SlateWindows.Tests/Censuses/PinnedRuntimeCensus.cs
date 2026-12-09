// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;

namespace SlateWindows.Tests.Censuses;

/// <summary>#1614: in CI this test process, and every app it starts, runs on
/// the one runtime the pinned SDK bundles. Each job that runs .NET installs
/// that SDK into a folder of its own
/// (<c>scripts/windows/install-dotnet-sdk.ps1</c>) and names the folder in
/// <c>SLATE_PINNED_DOTNET_ROOT</c>, <c>DOTNET_ROOT</c> and
/// <c>DOTNET_ROOT_X64</c>; the job's Check step has already held that folder
/// to exactly the pinned runtime. <c>actions/setup-dotnet</c> paired the
/// newest NETCore with the image's older WindowsDesktop in every WPF
/// process, so this reads what the process really loaded: CoreLib and WPF
/// from that folder at one version, the version the runtime reports, and the
/// root an app this process starts inherits. Off CI the variable is unset and
/// the fact skips; in a CI job (<c>GITHUB_ACTIONS</c> is <c>true</c>) an unset
/// variable fails it, so a step that clears the variable cannot turn the proof
/// into a skip. Tagged for the census tier, so the app job runs it in both
/// tiers; its twin in the shell gate's project is <c>PinnedRuntimeTests</c>.</summary>
[Trait("tier", "census")]
public sealed class PinnedRuntimeCensus
{
    [Fact]
    public void TheTestProcessRunsTheRuntimeThePinnedSdkBundles()
    {
        string? pinned = Environment.GetEnvironmentVariable("SLATE_PINNED_DOTNET_ROOT");
        // In a CI job the install step names the folder, so an unset variable means a later step cleared it: the
        // fact fails there instead of skipping, which would prove nothing (the diff red team's m1).
        Assert.False(
            string.IsNullOrEmpty(pinned) && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true",
            "SLATE_PINNED_DOTNET_ROOT is unset in a CI job (GITHUB_ACTIONS is true): the install step names it, so a step since then cleared it, and this fact would prove nothing (#1614)");
        Assert.SkipWhen(
            string.IsNullOrEmpty(pinned),
            "SLATE_PINNED_DOTNET_ROOT is unset: this process runs outside a CI job's install of the pinned SDK (#1614)");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pinned!));
        string runtime = Environment.Version.ToString();

        Assert.Equal(
            Path.Combine(root, "shared", "Microsoft.NETCore.App", runtime),
            Path.GetDirectoryName(typeof(object).Assembly.Location),
            ignoreCase: true);
        Assert.Equal(
            Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App", runtime),
            Path.GetDirectoryName(Assembly.Load(new AssemblyName("PresentationFramework")).Location),
            ignoreCase: true);
        string? inherited = Environment.GetEnvironmentVariable("DOTNET_ROOT_X64");
        Assert.False(string.IsNullOrEmpty(inherited), "DOTNET_ROOT_X64 is unset, so an app this process starts finds the machine's .NET");
        Assert.Equal(root, Path.TrimEndingDirectorySeparator(Path.GetFullPath(inherited!)), ignoreCase: true);
    }
}
