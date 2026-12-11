// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;

namespace SlateWindows.AccessibilityTests;

/// <summary>#1614: the twin of <c>SlateWindows.Tests</c>'
/// <c>PinnedRuntimeCensus</c>, in the project the shell gate runs whole. The
/// gate's chain (the device-state guard, <c>dotnet test</c> in assembly
/// mode, <c>vstest.console</c>, <c>testhost.exe</c>, this process) runs on
/// the one runtime the pinned SDK bundles, and every <c>SlateWindows.exe</c>
/// it starts inherits that root. It reads only the environment and the
/// loaded assemblies, because the gate has no checkout. Off CI
/// <c>SLATE_PINNED_DOTNET_ROOT</c> is unset and the fact skips; in a CI job
/// (<c>GITHUB_ACTIONS</c> is <c>true</c>) an unset variable fails it.</summary>
public sealed class PinnedRuntimeTests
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
