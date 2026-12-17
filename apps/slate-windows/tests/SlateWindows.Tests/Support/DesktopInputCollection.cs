// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using Xunit.Sdk;
using Xunit.v3;

namespace SlateWindows.Tests;

/// <summary>
/// #2113: the facts that take the desktop itself. They inject real input (a key, a touch, a
/// drop, the pointer) or need the desktop's foreground or a real activation of the shell, so
/// they run after every other fact (<see cref="DesktopInputLastOrderer"/>).
/// </summary>
/// <remarks>
/// <para>
/// Why last, as measured on the desktop these facts run on locally (#2113). Its foreground lock
/// time-out reads 2147483647 ms, so it never passes. There, a process that injected the last
/// input may set the desktop's foreground, and keeps that right until other input arrives.
/// With it, every later fact's window comes to the front as soon as the fact gives it the keys,
/// through <c>Window.Activate</c> or through WPF's own keyboard focus. Another program that
/// comes forward during such a fact then deactivates the shell, WPF takes the keys off it, and
/// a fact that reads them finds them on nothing. Without the right, a fact's activation and its
/// keys stay on its own thread, where no other program can take them: that is how every other
/// fact runs there.
/// </para>
/// <para>
/// Not known: the time-out on CI's runners. Where it has passed with no input, any process may
/// set the foreground, and running these facts last takes no right away from the others.
/// </para>
/// <para>
/// <c>DesktopInputCensus</c> holds every call that injects input or sets the foreground to
/// this collection, and checks that the orderer is the assembly's and puts it last.
/// </para>
/// </remarks>
[CollectionDefinition(Name)]
public sealed class DesktopInputCollection
{
    /// <summary>The collection's name, which the facts name in their <c>[Collection]</c>.</summary>
    public const string Name = "The desktop's input and foreground";
}

/// <summary>
/// #2113: the assembly's test collection order: xUnit's default order, with
/// <see cref="DesktopInputCollection"/> moved after every other collection. A run whose filter
/// selects none of its facts (the census tier, a model shard) keeps the default order.
/// </summary>
public sealed class DesktopInputLastOrderer : ITestCollectionOrderer
{
    public IReadOnlyCollection<TTestCollection> OrderTestCollections<TTestCollection>(IReadOnlyCollection<TTestCollection> testCollections)
        where TTestCollection : ITestCollection
    {
        IReadOnlyCollection<TTestCollection> ordered = DefaultTestCollectionOrderer.Instance.OrderTestCollections(testCollections);
        return [.. ordered.Where(collection => !TakesTheDesktop(collection)), .. ordered.Where(collection => TakesTheDesktop(collection))];
    }

    /// <summary>Whether <paramref name="collection"/> is <see cref="DesktopInputCollection"/>.</summary>
    internal static bool TakesTheDesktop(ITestCollection collection) =>
        collection.TestCollectionDisplayName == DesktopInputCollection.Name;
}
