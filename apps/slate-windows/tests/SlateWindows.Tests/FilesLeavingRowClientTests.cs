// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using static SlateWindows.Tests.FilesRegionLandingTests;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-18 (#1671), as a screen reader meets it. WPF raises
/// <c>ElementRemovedFromSelection</c> from a selected row as the publication
/// deselects it on its way out, and NVDA answers that event by reading the
/// row's states. A UI Automation client on other threads listens for the
/// event on the shipped Files tree and reads the row's enabled state inside
/// its handler: the read is refused as "element not available", never
/// answered false. The facts connect a client, so they run in the pin
/// facts' collection, alone.
/// </summary>
[Collection(nameof(FilesPinRowsCollection))]
public sealed class FilesLeavingRowClientTests
{
    /// <summary>The issue's vault (a.md and b.md in "Today", p.md alone in
    /// "Older"), the reader on p.md, Delete through the sidebar. The client
    /// hears p.md's row deselected; its read of the row's enabled state,
    /// made in the handler, and its read of the element it held from before
    /// the delete are both refused as "not available".</summary>
    [Fact]
    public void AClientHearingARowDeselectedNeverReadsItDisabled() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(2)), ("b.md", DateTime.Today.AddMinutes(1)), ("p.md", DateTime.Now.AddDays(-60)));
        host.Initialize();
        UseDateGroups(host);
        var opened = new List<string>();
        _ = LandOnRow(host, GroupHeader(host, "Older").Children.Single(node => node.Path == "p.md"), opened);
        using DeselectionClient client = DeselectionClient.Connect(host);
        Assert.Equal("True", client.ReadHeldRow());

        host.Sidebar.DeleteCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.TrashCompletion.IsCompleted), "the delete never finished");
        Settle(host);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => client.Heard().Count > 0),
            "premise: the client never heard a row deselected");

        List<(string Name, string Enabled)> heard = client.Heard();
        foreach ((string name, string enabled) in heard)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"ElementRemovedFromSelection from '{name}': enabled read in the handler: {enabled}");
        }

        Assert.Contains(heard, read => read.Name.StartsWith("p.md", StringComparison.Ordinal));
        Assert.All(heard, read => Assert.Equal("not available", read.Enabled));
        Assert.Equal("not available", client.ReadHeldRow());
        AssertKeysOnUnselected(GroupHeader(host, "Today"));
        Assert.Empty(opened);
    });

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "Files leaving-row fixture timed out.");

    /// <summary>A UI Automation client on other threads, as a screen reader
    /// connects: it holds p.md's row, listens for every row of the Files
    /// tree deselected, and reads the row's enabled state live inside its
    /// handler (the name is the one cached as the event was raised). On
    /// dispose it removes every handler UI Automation holds for the
    /// process.</summary>
    private sealed class DeselectionClient : IDisposable
    {
        private readonly object _gate = new();
        private readonly List<(string Name, string Enabled)> _heard = [];
        private AutomationElement? _row;

        private DeselectionClient()
        {
        }

        public static DeselectionClient Connect(Host host)
        {
            nint window = Assert.IsType<HwndSource>(PresentationSource.FromVisual(host.Tree)).Handle;
            var client = new DeselectionClient();
            _ = On(() =>
            {
                AutomationElement tree = AutomationElement.FromHandle(window).FindFirst(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "FilesTree"))
                    ?? throw new InvalidOperationException("the client found no Files tree");
                client._row = tree
                    .FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem))
                    .Cast<AutomationElement>()
                    .Single(row => row.Current.Name.StartsWith("p.md", StringComparison.Ordinal));
                var cache = new CacheRequest();
                cache.Add(AutomationElement.NameProperty);
                using (cache.Activate())
                {
                    Automation.AddAutomationEventHandler(
                        SelectionItemPattern.ElementRemovedFromSelectionEvent,
                        tree,
                        TreeScope.Subtree,
                        client.OnDeselected);
                }

                return 0;
            });
            return client;
        }

        /// <summary>Every deselection heard so far.</summary>
        public List<(string Name, string Enabled)> Heard()
        {
            lock (_gate)
            {
                return [.. _heard];
            }
        }

        /// <summary>The enabled state of the row held from before the
        /// delete, read live.</summary>
        public string ReadHeldRow() => On(() => ReadEnabled(_row!));

        public void Dispose() => _ = On(() =>
        {
            Automation.RemoveAllEventHandlers();
            return 0;
        });

        private void OnDeselected(object sender, AutomationEventArgs e)
        {
            var row = (AutomationElement)sender;
            string name;
            try
            {
                name = row.Cached.Name;
            }
            catch (InvalidOperationException)
            {
                name = "<no cached name>";
            }

            string enabled = ReadEnabled(row);
            lock (_gate)
            {
                _heard.Add((name, enabled));
            }
        }

        private static string ReadEnabled(AutomationElement row)
        {
            try
            {
                return row.Current.IsEnabled ? "True" : "False";
            }
            catch (ElementNotAvailableException)
            {
                return "not available";
            }
        }

        /// <summary>Runs <paramref name="work"/> on a thread of its own while
        /// this thread pumps, so the tree's provider answers.</summary>
        private static T On<T>(Func<T> work)
        {
            Task<T> task = Task.Run(work);
            PumpedDispatcher.PumpUntilDrained(task, TimeSpan.FromSeconds(60));
            return task.Result;
        }
    }
}
