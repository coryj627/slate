// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using SlateWindows.Commands;

namespace SlateWindows.Tests;

/// <summary>
/// W5-1 (#741): the chord table is the single source of truth (contract
/// P12, invariant PINV-5), the Windows spoken-hotkey producer exists and
/// every stored row matches it, the declared modifier rule is applied or a
/// divergence is recorded, and the table agrees with the chord surface the
/// app actually delivers (contract P13c).
/// </summary>
public sealed class ChordTableTests
{
    /// <summary>Set to regenerate <c>chords.json</c> from the table rather
    /// than verify against it — the insta/trybuild pattern. Off in CI, so a
    /// hand edit to the JSON fails the build instead of silently becoming a
    /// second source of truth.</summary>
    private const string UpdateEnvironmentVariable = "SLATE_CHORDS_UPDATE";

    private static readonly JsonSerializerOptions ProjectionOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [Fact]
    public void WindowsSpokenProducer_InvertsTokenOrderRelativeToMac()
    {
        // The failure this producer exists to prevent: substituting words
        // into the mac glyph string. `⇧⌘O` speaks "Shift Command O"; the
        // Windows chord for the same command speaks "Control Shift O".
        Assert.Equal("Shift Command O", MacHotkeySpoken.Spoken("⇧⌘O"));
        Assert.Equal("Control Shift O", WindowsHotkeySpoken.Spoken("Ctrl+Shift+O"));

        Assert.Equal("Control Backslash", WindowsHotkeySpoken.Spoken("Ctrl+\\"));
        Assert.Equal("Control Alt Left Bracket", WindowsHotkeySpoken.Spoken("Ctrl+Alt+["));
        Assert.Equal("Control Alt Right Bracket", WindowsHotkeySpoken.Spoken("Ctrl+Alt+]"));
        Assert.Equal("Control Alt Equals", WindowsHotkeySpoken.Spoken("Ctrl+Alt+="));
        Assert.Equal("Control Alt Minus", WindowsHotkeySpoken.Spoken("Ctrl+Alt+-"));
        Assert.Equal(
            "Control Alt Shift Left Arrow",
            WindowsHotkeySpoken.Spoken("Ctrl+Alt+Shift+Left"));
        Assert.Equal("Control Backspace", WindowsHotkeySpoken.Spoken("Ctrl+Backspace"));
        Assert.Equal("Control Enter", WindowsHotkeySpoken.Spoken("Ctrl+Enter"));
        Assert.Equal("Escape", WindowsHotkeySpoken.Spoken("Escape"));
        Assert.Equal("F2", WindowsHotkeySpoken.Spoken("F2"));
        Assert.Equal("Control 7", WindowsHotkeySpoken.Spoken("Ctrl+7"));
        Assert.Equal("Control Comma", WindowsHotkeySpoken.Spoken("Ctrl+,"));
        Assert.Equal("Control Period", WindowsHotkeySpoken.Spoken("Ctrl+."));
        Assert.Equal("Control Slash", WindowsHotkeySpoken.Spoken("Ctrl+/"));
        Assert.Equal("Control Semicolon", WindowsHotkeySpoken.Spoken("Ctrl+;"));
        Assert.Equal("Control Quote", WindowsHotkeySpoken.Spoken("Ctrl+'"));
        Assert.Equal("Control Backtick", WindowsHotkeySpoken.Spoken("Ctrl+`"));
        Assert.Equal("Control Space", WindowsHotkeySpoken.Spoken("Ctrl+Space"));
        Assert.Equal("Control Plus", WindowsHotkeySpoken.Spoken("Ctrl++"));

        // A chordless row projects null; an empty chord speaks nothing. The
        // two must not collapse into each other, or a row with no chord
        // would render an empty trailing fragment in its accessible name.
        Assert.Null(WindowsHotkeySpoken.Spoken(null));
        Assert.Equal(string.Empty, WindowsHotkeySpoken.Spoken(string.Empty));
        Assert.Null(MacHotkeySpoken.Spoken(null));
        Assert.Equal(string.Empty, MacHotkeySpoken.Spoken(string.Empty));
    }

    [Fact]
    public void EveryStoredSpokenString_EqualsWhatTheProducerGenerates()
    {
        // Contract P12: `windowsSpoken` had zero producers and zero
        // consumers before W5-1 — 35 hand-authored literals. This is the
        // fact that keeps the column honest.
        foreach (JsonNode? row in EveryStoredRow())
        {
            string id = row!["id"]!.GetValue<string>();
            string? windows = row["windows"]?.GetValue<string>();
            string? spoken = row["windowsSpoken"]?.GetValue<string>();
            Assert.Equal(WindowsHotkeySpoken.Spoken(windows), spoken);

            string? macChord = row["macChord"]?.GetValue<string>();
            Assert.Equal(MacHotkeySpoken.Spoken(macChord), row["mac"]?.GetValue<string>());
            Assert.False(
                windows is null && spoken is not null,
                $"{id} stores a spoken string with no Windows chord.");
        }
    }

    [Fact]
    public void MacSpokenColumn_PreservesEveryPreW51Literal()
    {
        // The mac column became a projection of the authored glyph chord in
        // W5-1. These are the literals the file carried before, so a wrong
        // glyph shows up here rather than as silent drift.
        var expected = new Dictionary<string, string>
        {
            ["slate.vault.open"] = "Shift Command O",
            ["slate.workspace.quickOpen"] = "Command O",
            ["slate.workspace.newTab"] = "Command T",
            ["slate.workspace.closeTab"] = "Command W",
            ["slate.workspace.reopenClosedTab"] = "Shift Command T",
            ["slate.workspace.nextTab"] = "Shift Command Right Bracket",
            ["slate.workspace.previousTab"] = "Shift Command Left Bracket",
            ["slate.workspace.splitRight"] = "Command Backslash",
            ["slate.workspace.splitDown"] = "Option Command Backslash",
            ["slate.workspace.focusPaneLeft"] = "Option Command Left Arrow",
            ["slate.workspace.focusPaneRight"] = "Option Command Right Arrow",
            ["slate.workspace.focusPaneAbove"] = "Option Command Up Arrow",
            ["slate.workspace.focusPaneBelow"] = "Option Command Down Arrow",
            ["slate.workspace.moveTabLeft"] = "Control Command Left Arrow",
            ["slate.workspace.moveTabRight"] = "Control Command Right Arrow",
            ["slate.workspace.growPane"] = "Option Command Equals",
            ["slate.workspace.shrinkPane"] = "Option Command Minus",
            ["slate.view.toggleRightPane"] = "Option Command I",
            ["slate.sidebar.focusFilter"] = "Option Command F",
            ["slate.sidebar.historyBack"] = "Control Command Left Bracket",
            ["slate.sidebar.historyForward"] = "Control Command Right Bracket",
            ["slate.file.cancelImport"] = "Command Period",
            ["slate.editor.toggleViewMode"] = "Shift Command E",
            ["slate.editor.bulkRenameProperties"] = "Shift Command R",
            ["slate.navigation.jumpToBibliography"] = "Command J",
            ["slate.editor.citationSummary"] = "Shift Command J",
        };

        foreach ((string id, string spoken) in expected)
        {
            ChordTableEntry row = RequireRow(id);
            Assert.Equal(spoken, row.MacSpoken);
        }
    }

    [Fact]
    public void EveryRow_EitherFollowsTheModifierRule_OrRecordsADivergence()
    {
        // Contract P12: the table states the rule it follows and marks every
        // deviation as a recorded divergence with a reason. Record, never
        // rebind — the app's shipped chords are not touched here.
        var divergent = new List<string>();
        foreach (ChordTableEntry row in ChordTable.Entries)
        {
            if (row.MacChord is null || row.WindowsChord is null)
            {
                Assert.True(
                    row.Divergence is null || row.MacChord is not null,
                    $"{row.Id} records a divergence with no mac chord to diverge from.");
                continue;
            }

            string predicted = MacToWindowsChordRule.Apply(row.MacChord)!;
            if (row.WindowsChord == predicted)
            {
                Assert.Null(row.Divergence);
                continue;
            }

            divergent.Add(row.Id);
            Assert.False(
                string.IsNullOrWhiteSpace(row.Divergence),
                $"{row.Id} ships {row.WindowsChord} but the declared rule predicts "
                + $"{predicted}, and it records no divergence reason.");
        }

        // The complete recorded-divergence set. A new one has to be added
        // here deliberately, which is the point.
        Assert.Equal(
            new[]
            {
                // W6-1 PR C (#745): mac's ⌃⌘I predicts Ctrl+Alt+I, which
                // slate.view.toggleRightPane holds at Global scope — live
                // while a canvas is focused, so a real collision. Owner
                // decision D-2 disambiguates with Shift (G18 precedent).
                "slate.canvas.createConnectedCard",
                "slate.canvas.newCard",
                "slate.canvas.whereAmI",
                "slate.file.cancelImport",
                "slate.file.rename",
                // W6-2 PR C (C-8): the graph's Where-am-I shares the canvas
                // row's Shift disambiguation (D-2).
                "slate.graph.whereAmI",
                "slate.sidebar.openShortcut1",
                "slate.sidebar.openShortcut2",
                "slate.sidebar.openShortcut3",
                "slate.sidebar.openShortcut4",
                "slate.sidebar.openShortcut5",
                "slate.sidebar.openShortcut6",
                "slate.sidebar.openShortcut7",
                "slate.sidebar.openShortcut8",
                "slate.sidebar.openShortcut9",
                "slate.workspace.moveTabLeft",
                "slate.workspace.moveTabRight",
                // W5-4 (F6/FD-4): mac's ⌘⌫ predicts Ctrl+Backspace, but
                // the bare Delete key is the platform deletion convention.
                // §E TE-11 (ED-1): mac's ⇧⌘Z predicts Ctrl+Shift+Z;
                // Windows keeps Ctrl+Y, the structural pair's convention,
                // and registers no alias.
                "windows.canvas.redoHistory",
                "windows.sidebar.deleteSelected",
                // W5-4 (F10): mac's ⇧⌘Z predicts Ctrl+Shift+Z, but
                // Ctrl+Y is the platform redo convention — decision 12.
                "windows.sidebar.redoStructural",
            },
            divergent.OrderBy(id => id, System.StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void ModifierRule_MapsControlToAltAndKeepsCanonicalTokenOrder()
    {
        Assert.Equal("Ctrl+Shift+O", MacToWindowsChordRule.Apply("⇧⌘O"));
        Assert.Equal("Ctrl+Alt+[", MacToWindowsChordRule.Apply("⌃⌘["));
        Assert.Equal("Ctrl+Alt+Left", MacToWindowsChordRule.Apply("⌥⌘←"));
        Assert.Equal("Ctrl+Alt+Left", MacToWindowsChordRule.Apply("⌃⌘←"));
        Assert.Equal("Ctrl+Backspace", MacToWindowsChordRule.Apply("⌘⌫"));
        Assert.Equal("Alt+1", MacToWindowsChordRule.Apply("⌃1"));

        // The collision the ⌃-to-Alt rule creates, and the reason
        // moveTabLeft/Right had to diverge.
        Assert.Equal(
            MacToWindowsChordRule.Apply("⌥⌘←"),
            MacToWindowsChordRule.Apply("⌃⌘←"));
    }

    [Fact]
    public void ChordsJson_IsExactlyTheTablesProjection()
    {
        string path = ChordsPath();
        string onDisk = File.ReadAllText(path);
        var root = (JsonObject)JsonNode.Parse(onDisk)!;

        // deliveryEvidence must survive the projection untouched:
        // scripts/generate-parity-matrix.py performs twelve fatal
        // validations on that object.
        JsonNode evidenceBefore = root["deliveryEvidence"]!.DeepClone();

        ChordTable.Project(root);

        // System.Text.Json's indented writer emits Environment.NewLine, and
        // .gitattributes is `* -text` — so normalise to LF explicitly rather
        // than letting the checked-in file flip to CRLF on a Windows run.
        string expected = root.ToJsonString(ProjectionOptions)
            .Replace("\r\n", "\n", System.StringComparison.Ordinal) + "\n";

        Assert.True(
            JsonNode.DeepEquals(evidenceBefore, root["deliveryEvidence"]),
            "the projection mutated deliveryEvidence");

        if (Environment.GetEnvironmentVariable(UpdateEnvironmentVariable) == "1")
        {
            File.WriteAllText(path, expected, new UTF8Encoding(false));
            return;
        }

        Assert.True(
            onDisk == expected,
            $"chords.json is not the chord table's projection. Re-run with "
            + $"{UpdateEnvironmentVariable}=1 to regenerate it, and never hand-edit "
            + "the file: the table is the single source of truth (PINV-5).");
    }

    /// <summary>
    /// Command rows that deliberately share a chord string, keyed by the
    /// ids in ordinal order, each with the reason their delivery sites
    /// are disjoint (W6-1 PR C, contract C16).
    /// </summary>
    /// <remarks>
    /// Recorded per PAIR rather than inferred from "the scopes differ",
    /// because differing scopes are not automatically disjoint — the
    /// canvas TABLE is a grid, so <c>ChordScope.Grid</c> and
    /// <c>ChordScope.Canvas</c> are live at the same instant there. The
    /// reason has to say why that is still correct, and for Ctrl+F it is
    /// because both rows end in the SAME action.
    /// </remarks>
    private static readonly Dictionary<string, string> SharedCommandChords =
        new(System.StringComparer.Ordinal)
        {
            // WB-22 (#1112, WD12 disposition 1): the whole Ctrl+F command
            // group under one key — it REPLACES the base/canvas pair entry.
            ["slate.bases.quickFilter | slate.canvas.filterCards | slate.editor.findInNote"] =
                "Ctrl+F. Disjoint by DELIVERY: on a Base the grid's FilterCommand gesture "
                + "handles it while the grid holds the keys, and on a canvas the surface's "
                + "tunnelling handler does — on "
                + "the canvas TABLE the grid's FilterCommand, which is subscribed to the "
                + "canvas filter, so the Grid and Canvas rows agree by construction and "
                + "the navigator stands aside there — both before the key bubbles to the "
                + "window; the window's KeyBinding (Global, bubbling, never in "
                + "Window_PreviewKeyDown) acts only on a key no surface claimed: the find "
                + "bar for a note in either mode, vault search otherwise — a Base outside "
                + "its grid included (mac's never-inert rule; WD12 disposition 1).",
            ["slate.canvas.cancelMode | slate.file.cancelImport"] =
                "Escape. The import row is Global but acts only while an import is "
                + "running, and it is delivered from Window_PreviewKeyDown, which "
                + "TUNNELS BEFORE the canvas surface — so an import in flight keeps "
                + "Escape and the canvas ladder never sees it. With no import the "
                + "global arm does nothing and the ladder consumes one rung "
                + "(contract C6).",
            // W6-2 PR C (C-8, C-11): the two Where-am-I rows share the chord and
            // are disjoint by DELIVERY — the canvas surface's and the graph
            // surface's tunnelling handlers, never focused at once.
            ["slate.canvas.whereAmI | slate.graph.whereAmI"] =
                "Ctrl+Alt+Shift+I. Disjoint by DELIVERY: the canvas surface's and the "
                + "graph surface's tunnelling handlers, never focused at once.",
            // W6-2 PR D (Term V3, C-11): the three viewport chords the graph
            // shares with the canvas rows — the same reason, C-8's.
            ["slate.canvas.zoomIn | slate.graph.zoomIn"] =
                "Ctrl+=. Disjoint by DELIVERY: the canvas surface's and the graph "
                + "surface's tunnelling handlers, never focused at once.",
            ["slate.canvas.zoomOut | slate.graph.zoomOut"] =
                "Ctrl+-. Disjoint by DELIVERY: the canvas surface's and the graph "
                + "surface's tunnelling handlers, never focused at once.",
            ["slate.canvas.actualSize | slate.graph.actualSize"] =
                "Ctrl+0. Disjoint by DELIVERY: the canvas surface's and the graph "
                + "surface's tunnelling handlers, never focused at once.",
        };

    [Fact]
    public void CommandRows_HaveNoActiveChordCollision()
    {
        // The W1 invariant, restated over the table rather than the file:
        // no two COMMAND rows may share a chord — with the same
        // focus-scope carve-out surface rows have always had, and each
        // sharing recorded by id pair rather than inferred from the
        // scopes alone (W6-1 PR C, contract C16). Ctrl+Enter in the
        // editor and in Quick Open are never live at the same moment;
        // W6-1's canvas rows are the first COMMAND rows that need the
        // same reading, and D-2 anticipated it ("the same-string /
        // different-scope precedent Ctrl+F already sets").
        var liveKeys = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (IGrouping<string, ChordTableEntry> group in ChordTable.Entries
            .Where(row => row.IsCommandId && row.WindowsChord is not null)
            .GroupBy(row => row.WindowsChord!, System.StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() == 1)
            {
                continue;
            }

            string[] ids = group
                .Select(row => row.Id)
                .OrderBy(id => id, System.StringComparer.Ordinal)
                .ToArray();
            string key = string.Join(" | ", ids);
            liveKeys.Add(key);
            Assert.True(
                SharedCommandChords.TryGetValue(key, out string? reason),
                $"command rows {key} all ship {group.Key}. Two commands on one "
                + "chord is a collision unless their delivery scopes make them "
                + "disjoint AND that is RECORDED — add the pair to "
                + nameof(SharedCommandChords) + " with the reason, or rebind.");
            Assert.False(string.IsNullOrWhiteSpace(reason));
            Assert.Equal(
                group.Count(),
                group.Select(row => row.Scope).Distinct().Count());
        }

        // Staleness in the other direction: a recorded sharing whose rows
        // no longer share is an excuse sitting where the next real
        // collision would be.
        foreach (string key in SharedCommandChords.Keys)
        {
            string[] ids = key.Split(" | ");
            ChordTableEntry[] rows = ids.Select(RequireRow).ToArray();
            Assert.True(
                rows.Select(row => row.WindowsChord)
                    .Distinct(System.StringComparer.OrdinalIgnoreCase)
                    .Count() == 1,
                $"{key} is recorded as sharing a chord, but the rows no longer "
                + "share one — the entry is stale.");
            // WB-22: every recorded key is a LIVE group's whole key, so a
            // superseded entry cannot stay beside its successor.
            Assert.True(
                liveKeys.Contains(key),
                $"{key} is not the key of any live command group; a group that grew "
                + "or shrank is recorded under its new key, never beside it.");
        }

        // Two surface rows sharing a chord must be in different scopes.
        foreach (IGrouping<string, ChordTableEntry> group in ChordTable.Entries
            .Where(row => !row.IsCommandId && row.WindowsChord is not null)
            .GroupBy(row => row.WindowsChord!, System.StringComparer.OrdinalIgnoreCase))
        {
            Assert.Equal(
                group.Count(),
                group.Select(row => row.Scope).Distinct().Count());
        }
    }

    [Fact]
    public void TableCoversEveryDeclarativelyBoundChord_AndNothingStale()
    {
        HashSet<string> declared = ChordTable.Entries
            .Where(row => row.WindowsChord is not null)
            .Select(row => row.WindowsChord!)
            .ToHashSet(System.StringComparer.Ordinal);

        HashSet<string> windowBindings = KeyBindingChords("MainWindow.xaml");
        foreach (string chord in windowBindings
            .Union(KeyBindingChords("WorkspaceTemplates.xaml"))
            .Union(MenuGestureStrings())
            .Union(ReadingNavigatorChords())
            .Union(GridGestureChords()))
        {
            Assert.True(declared.Contains(chord), $"{chord} ships but the table omits it.");
        }

        // Scope-keyed, and BOTH sides derived from the shipping sources.
        // The previous form built its expectations from the same table it
        // was checking — Assert.Contains(("Up", PropertyRow), declared)
        // only restated that the table had a row it already had. Codex
        // found the consequence: deleting the real StepUpCommand binding,
        // or the splitter's arrow arm, left every scoped assertion green.
        foreach ((ChordScope scope, HashSet<string> shipped) in ScopedProductionChords())
        {
            HashSet<string> tabled = ChordTable.Entries
                .Where(row => row.Scope == scope && row.WindowsChord is not null)
                .Select(row => row.WindowsChord!)
                .ToHashSet(System.StringComparer.Ordinal);

            Assert.NotEmpty(shipped);
            foreach (string chord in shipped)
            {
                Assert.True(
                    tabled.Contains(chord),
                    $"{chord} ships in {scope} scope but the table has no row for "
                    + "it in that scope — another scope's row cannot stand in.");
            }

            foreach (string chord in tabled)
            {
                Assert.True(
                    shipped.Contains(chord),
                    $"the table claims {chord} in {scope} scope but no shipping "
                    + "source delivers it — the row is stale, or the chord moved.");
            }
        }

        // Reverse direction (contract P13c): every globally scoped row must
        // be delivered by a window KeyBinding, unless its row id is on the
        // imperative allow-list below.
        foreach (ChordTableEntry row in ChordTable.Entries
            .Where(row => row.Scope == ChordScope.Global))
        {
            if (ImperativeGlobalRows.ContainsKey(row.Id))
            {
                continue;
            }

            Assert.True(
                windowBindings.Contains(row.WindowsChord!),
                $"{row.Id} claims global scope for {row.WindowsChord} but no "
                + "MainWindow.xaml KeyBinding delivers it.");
        }

        // Allow-list staleness, checked in BOTH directions — mac's rule, and
        // what makes an allow-list non-bypassable. An entry whose row is gone
        // or whose chord became declarative fails here rather than lingering.
        foreach ((string id, ImperativeChord entry) in ImperativeGlobalRows)
        {
            Assert.False(
                string.IsNullOrWhiteSpace(entry.Reason),
                $"allow-listed row {id} carries no reason.");
            ChordTableEntry row = RequireRow(id);
            Assert.Equal(ChordScope.Global, row.Scope);
            if (entry.SharesTheChordWithAnotherClaimant)
            {
                continue;
            }

            Assert.False(
                windowBindings.Contains(row.WindowsChord!),
                $"allow-list entry {id} now has a MainWindow.xaml KeyBinding for "
                + $"{row.WindowsChord} — the entry is stale and must be removed.");
        }
    }

    [Fact]
    public void EveryUnregisteredRow_RecordsAReason_AndEveryRegisteredRowIsDescribed()
    {
        // PR-4: dispositions, not silent registration.
        foreach (ChordTableEntry row in ChordTable.Entries)
        {
            Assert.Equal(row.WindowsChord is null, row.Scope == ChordScope.None);
            Assert.False(
                string.IsNullOrWhiteSpace(row.Id) || row.Id.EndsWith('.'),
                $"malformed row id '{row.Id}'.");

            if (row.IsRegistered)
            {
                Assert.False(string.IsNullOrWhiteSpace(row.Label));
                Assert.False(string.IsNullOrWhiteSpace(row.Hint));
                Assert.Null(row.Reason);
            }
            else
            {
                Assert.False(
                    string.IsNullOrWhiteSpace(row.Reason),
                    $"{row.Id} is not registered and records no reason.");
            }
        }

        // The eleven orphans PR-4 names, each with its recorded decision.
        Assert.True(ChordTable.Find(ChordTable.Ids.FocusNextPane)!.IsRegistered);
        Assert.True(ChordTable.Find(ChordTable.Ids.FocusPreviousPane)!.IsRegistered);
        Assert.True(ChordTable.Find(ChordTable.Ids.SidebarToggleTags)!.IsRegistered);
        Assert.True(ChordTable.Find(ChordTable.Ids.ToggleLayout)!.IsRegistered);
        Assert.False(ChordTable.Find("windows.quickOpen.moveNext")!.IsRegistered);
        Assert.False(ChordTable.Find("windows.quickOpen.movePrevious")!.IsRegistered);
        Assert.False(ChordTable.Find("windows.quickOpen.openCurrentTab")!.IsRegistered);
        Assert.False(ChordTable.Find("windows.quickOpen.openNewTab")!.IsRegistered);
        Assert.False(ChordTable.Find("windows.quickOpen.openSplitRight")!.IsRegistered);
        Assert.False(ChordTable.Find("windows.quickOpen.openSplitDown")!.IsRegistered);
        Assert.False(ChordTable.Find("windows.propertyRow.editorVerbs")!.IsRegistered);
    }

    /// <summary>Plan 47 CB-46 (#1955): the sort family's reason names no
    /// control the window does not have. The Files toolbar's Sort and group
    /// menu, built in code, delivers the six orders and Group by date
    /// (#1856); MainWindow.xaml binds no combo box to SortMode and no
    /// check box to GroupByDate. A reason that names a combo box or a check
    /// box, in either spelling, needs one in MainWindow.xaml bound to the
    /// property it delivers.</summary>
    [Fact]
    public void TheSortFamilysReasonNamesNoControlTheWindowDoesNotHave()
    {
        XDocument window = XDocument.Load(Path.Combine(SourceRoot(), "MainWindow.xaml"));
        bool Bound(string control, string property) => window.Descendants()
            .Where(element => element.Name.LocalName == control)
            .Any(element => element.Attributes().Any(attribute => Regex.IsMatch(
                attribute.Value, @"\{Binding\s+(Path=)?([\w.]+\.)?" + property + @"\b")));
        bool Names(string reason, string control) =>
            Regex.IsMatch(reason, control, RegexOptions.IgnoreCase);

        string[] family =
        [
            "slate.sidebar.sortNameAsc", "slate.sidebar.sortNameDesc",
            "slate.sidebar.sortCreatedDesc", "slate.sidebar.sortCreatedAsc",
            "slate.sidebar.sortModifiedDesc", "slate.sidebar.sortModifiedAsc",
            "slate.sidebar.toggleDateGrouping",
        ];
        foreach (string id in family)
        {
            ChordTableEntry row = RequireRow(id);
            Assert.False(row.IsRegistered, $"{id} is registered, so it records no reason to check.");
            string reason = row.Reason!;
            if (Names(reason, @"combo\s*box"))
            {
                Assert.True(
                    Bound("ComboBox", "SortMode"),
                    $"{id}'s reason names a sort combo box, and MainWindow.xaml binds no ComboBox "
                    + "to SortMode: the Files toolbar's Sort and group menu holds the sort (#1856).");
            }

            if (Names(reason, @"check\s*box"))
            {
                Assert.True(
                    Bound("CheckBox", "GroupByDate"),
                    $"{id}'s reason names a Group by date check box, and MainWindow.xaml binds no "
                    + "CheckBox to GroupByDate: the Files toolbar's Sort and group menu holds it (#1856).");
            }
        }
    }

    /// <summary>Plan 47 CB-46 (#1955): no reason in the table cites a source
    /// line. A line moves whenever its file changes, so a reason names the
    /// file, the method or the element instead.</summary>
    [Fact]
    public void NoReasonCitesASourceLine()
    {
        string[] citing = ChordTable.Entries
            .Where(row => row.Reason is not null
                && Regex.IsMatch(row.Reason, @"\.(cs|xaml|swift|rs|json|md):\d"))
            .Select(row => row.Id)
            .ToArray();
        Assert.True(
            citing.Length == 0,
            "these rows' reasons cite a source line: " + string.Join(", ", citing));
    }

    [Fact]
    public void EveryReadingNavigatorChordIsRecorded_IncludingTheTwoAliases()
    {
        // PR-3: w3_spec.md claims the reading chords are "registered in
        // chords.json". They were not, before W5-1.
        string[] letters = ["H", "K", "L", "U", "T", "E", "C", "M", "D", "G", "O"];
        foreach (string letter in letters)
        {
            Assert.NotNull(ChordTable.Find($"windows.reading.next{letter}"));
            Assert.NotNull(ChordTable.Find($"windows.reading.previous{letter}"));
        }

        // U aliases L, G aliases D — same target, distinct chord strings, so
        // both must be recorded or the alias is an undocumented chord.
        Assert.Contains("list", ChordTable.Find("windows.reading.nextL")!.Label);
        Assert.Contains("alias for L", ChordTable.Find("windows.reading.nextU")!.Label);
        Assert.Contains("alias for D", ChordTable.Find("windows.reading.nextG")!.Label);
        Assert.Equal("Ctrl+Alt+U", ChordTable.Find("windows.reading.nextU")!.WindowsChord);
        Assert.Equal("Ctrl+Alt+G", ChordTable.Find("windows.reading.nextG")!.WindowsChord);

        // Plan 47 CB-26: the callout pair is Ctrl+Alt+O (the owner's answer of
        // 2026-11-29); Ctrl+Alt+Q, taken on the owner's machine, is gone.
        Assert.Equal("Ctrl+Alt+O", ChordTable.Find("windows.reading.nextO")!.WindowsChord);
        Assert.Equal("Ctrl+Alt+Shift+O", ChordTable.Find("windows.reading.previousO")!.WindowsChord);
        Assert.Null(ChordTable.Find("windows.reading.nextQ"));
        Assert.Null(ChordTable.Find("windows.reading.previousQ"));

        // 32, plan 45 XB-9's math braille and source chords (#1591), and plan
        // 47 CB-26's callout pair (#1775).
        Assert.Equal(
            36,
            ChordTable.Entries.Count(row => row.Scope == ChordScope.Reading));
    }

    [Fact]
    public void NewCardAvoidsNVDARestartChordAndRetainsItsLegacyAlias()
    {
        ChordTableEntry canonical = RequireRow(ChordTable.Ids.CanvasNewCard);
        Assert.Equal("Ctrl+Alt+T", canonical.WindowsChord);
        Assert.Equal("Control Alt T", canonical.WindowsSpoken);
        Assert.Equal("⌥⌘N", canonical.MacChord);
        Assert.Equal(ChordScope.Canvas, canonical.Scope);
        Assert.True(canonical.IsRegistered);
        Assert.Contains("NVDA", canonical.Divergence);

        ChordTableEntry legacy = RequireRow("windows.canvas.newCardLegacy");
        Assert.Equal("Ctrl+Alt+N", legacy.WindowsChord);
        Assert.Equal(ChordScope.Canvas, legacy.Scope);
        Assert.False(legacy.IsRegistered);
        Assert.Contains("slate.canvas.newCard", legacy.Reason);

        ChordTableEntry connected = RequireRow(ChordTable.Ids.CanvasCreateConnectedCard);
        Assert.Equal("Ctrl+Alt+Shift+N", connected.WindowsChord);
        Assert.Equal(ChordScope.Canvas, connected.Scope);
        ChordTableEntry nextTable = RequireRow("windows.reading.nextT");
        Assert.Equal("Ctrl+Alt+T", nextTable.WindowsChord);
        Assert.Equal(ChordScope.Reading, nextTable.Scope);
        ChordTableEntry previousTable = RequireRow("windows.reading.previousT");
        Assert.Equal("Ctrl+Alt+Shift+T", previousTable.WindowsChord);
        Assert.Equal(ChordScope.Reading, previousTable.Scope);
        Assert.DoesNotContain(ChordTable.Entries, row =>
            row.Scope == ChordScope.Global && row.WindowsChord == canonical.WindowsChord);
    }

    /// <summary>§E TE-10 (IE-21): New Canvas is a FILE-section row on
    /// both hosts (mac registers slate.file.newCanvas in section .file,
    /// chordless) - registered, so the palette and the File menu both
    /// resolve it; deliberately NOT in the sidebar's pinned order,
    /// which is Sidebar-section only.</summary>
    [Fact]
    public void NewCanvasIsARegisteredChordlessFileRow()
    {
        ChordTableEntry row = RequireRow(ChordTable.Ids.NewCanvas);
        Assert.Equal("New Canvas", row.Label);
        Assert.Equal(uniffi.slate_uniffi.CommandSection.File, row.Section);
        Assert.True(row.IsRegistered);
        Assert.Null(row.MacChord);
        Assert.Null(row.WindowsChord);
        Assert.DoesNotContain(
            ChordTable.Ids.NewCanvas, ChordTable.SidebarPinnedOrder);
    }

    [Fact]
    public void SidebarPinnedOrder_MirrorsMacCatalogOrder_AndOnlyNamesRealIds()
    {
        // Contract P16: data, not policy. Registry.List() sorts by
        // (section, id), so an empty list renders Sidebar alphabetically.
        Assert.Equal(
            ChordTable.SidebarPinnedOrder.Length,
            ChordTable.SidebarPinnedOrder.Distinct(System.StringComparer.Ordinal).Count());
        Assert.Equal(ChordTable.Ids.SidebarOpen, ChordTable.SidebarPinnedOrder[0]);
        Assert.Equal(ChordTable.Ids.NewNote, ChordTable.SidebarPinnedOrder[1]);
        Assert.Equal(ChordTable.Ids.NewFolder, ChordTable.SidebarPinnedOrder[2]);

        foreach (string id in ChordTable.SidebarPinnedOrder)
        {
            ChordTableEntry row = RequireRow(id);
            Assert.True(row.IsRegistered, $"{id} is pinned but never registered.");
            Assert.Equal(uniffi.slate_uniffi.CommandSection.Sidebar, row.Section);
        }

        // Both directions: every registered Sidebar-section row is pinned.
        foreach (ChordTableEntry row in ChordTable.RegisteredRows
            .Where(row => row.Section == uniffi.slate_uniffi.CommandSection.Sidebar))
        {
            Assert.Contains(row.Id, ChordTable.SidebarPinnedOrder);
        }
    }

    private sealed record ImperativeChord(
        string Reason,
        bool SharesTheChordWithAnotherClaimant = false);

    /// <summary>
    /// Rows the shell delivers imperatively rather than through a
    /// <c>KeyBinding</c>, each with the reason it cannot be scraped.
    /// </summary>
    private static readonly Dictionary<string, ImperativeChord> ImperativeGlobalRows =
        BuildImperativeGlobalRows();

    private static Dictionary<string, ImperativeChord> BuildImperativeGlobalRows()
    {
        var rows = new Dictionary<string, ImperativeChord>(System.StringComparer.Ordinal)
        {
            [ChordTable.Ids.FocusFilter] = new(
                "MainWindow.xaml.cs:435 focuses the sidebar filter TextBox directly; "
                + "the Files menu advertises it with InputGestureText only."),
            [ChordTable.Ids.RenameEntry] = new(
                "MainWindow.xaml.cs:443 opens the rename expander and moves focus, "
                + "gated on the file tree having focus."),
            [ChordTable.Ids.CancelImport] = new(
                "MainWindow.xaml.cs:417 cancels a running import, gated on IsImporting and "
                + "on no owner of the key being in play: an open modal surface (Quick Open "
                + "and the other overlays, every sheet), menu mode, the Files filter field "
                + "(focus in it with a filter active) or the inline rename box (focus in it "
                + "with a row being renamed) (#1272). Escape also has a window KeyBinding "
                + "(MainWindow.xaml) for the editor popover — a different claimant in "
                + "the PR-2 chain, so the no-KeyBinding staleness check is waived here.",
                SharesTheChordWithAnotherClaimant: true),
            ["windows.view.showCommandPalette"] = new(
                "W5-1: Ctrl+Shift+P is delivered from Window_PreviewKeyDown, not a "
                + "KeyBinding, because the palette exposes methods rather than "
                + "ICommands (PR-4). The red team found the chord shipping with no "
                + "table row at all — the scrape reads only declarative sources, so "
                + "an imperative chord must be allow-listed here to be checked."),
            [ChordTable.Ids.ToggleSearch] = new(
                "W5-2: Ctrl+Shift+F is delivered from Window_PreviewKeyDown, not a "
                + "KeyBinding. The close-out registered ToggleSearchCommand, but a "
                + "KeyBinding to it would bypass the modal-surface gate "
                + "(TryClearTheWayForSearch) that only the chord path applies — "
                + "the registered command is deliberately unguarded because the "
                + "palette invokes before dismissing (P9). Recorded here so the "
                + "W5-1 red-team finding (an imperative chord shipping with no "
                + "table row) cannot recur for search."),
            ["windows.sidebar.undoStructural"] = new(
                "W5-4 (F10): Ctrl+Z is delivered from Window_PreviewKeyDown, "
                + "tree-scoped (FilesTree.IsKeyboardFocusWithin) — a KeyBinding "
                + "would fire everywhere and steal the editor's own undo. mac "
                + "routes its ⌘Z twin through the responder chain, not the "
                + "registry, so this is a chord-only surface interaction on "
                + "both platforms."),
            ["windows.sidebar.redoStructural"] = new(
                "W5-4 (F10): the Ctrl+Y redo twin of undoStructural, same "
                + "tree-scoped imperative delivery."),
            ["windows.sidebar.deleteSelected"] = new(
                "W5-4 (F6, FD-4): the Delete key is delivered from "
                + "Window_PreviewKeyDown, tree-scoped "
                + "(FilesTree.IsKeyboardFocusWithin) — a KeyBinding would "
                + "fire everywhere and eat Delete inside the editor and "
                + "every text field. mac scopes ⌘⌫ to its file tree the "
                + "same way."),
            [ChordTable.Ids.NewFromTemplate] = new(
                "W5-3 (T9): Ctrl+Shift+N is delivered from Window_PreviewKeyDown, "
                + "not a KeyBinding — a KeyBinding runs only for UNHANDLED key "
                + "events, so the pickers' selective swallows would eat the chord "
                + "and kill the DismissQuickOpen/DismissSearch supersession arms; "
                + "the imperative branch runs BEFORE those swallows. Unlike "
                + "toggleSearch, the registered command is NOT unguarded: the "
                + "admission (TemplateOpenAdmission → DecideTemplateOpen) runs "
                + "inside the workspace open, one gate for chord, menu, and "
                + "palette row — the palette transient is served by its "
                + "DismissPaletteThenOpen arm, mac's retire-then-stage rule."),
        };
        for (int slot = 1; slot <= 9; slot++)
        {
            rows[ChordTable.Ids.OpenShortcut(slot)] = new(ShortcutSlotReason);
        }

        return rows;
    }

    private const string ShortcutSlotReason =
        "MainWindow.xaml.cs:464 maps Ctrl plus a digit through ShortcutNumber (:594-606), "
        + "which also accepts the numeric keypad — nine KeyBindings could not express it.";

    private static ChordTableEntry RequireRow(string id) =>
        ChordTable.Find(id) ?? throw new Xunit.Sdk.XunitException($"no chord row for {id}");

    private static IEnumerable<JsonNode?> EveryStoredRow()
    {
        var root = (JsonObject)JsonNode.Parse(File.ReadAllText(ChordsPath()))!;
        return ((JsonArray)root["commands"]!).Concat((JsonArray)root["chordSurface"]!);
    }

    private static HashSet<string> KeyBindingChords(string xamlFileName)
    {
        XDocument document = XDocument.Load(
            Path.Combine(SourceRoot(), xamlFileName),
            LoadOptions.None);
        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (XElement binding in document.Descendants()
            .Where(element => element.Name.LocalName == "KeyBinding"))
        {
            string? key = binding.Attribute("Key")?.Value;
            if (key is null)
            {
                continue;
            }

            chords.Add(Canonical(binding.Attribute("Modifiers")?.Value, key));
        }

        return chords;
    }

    /// <summary>
    /// The chords the menu bar advertises, resolved through the table.
    /// </summary>
    /// <remarks>
    /// Menu accelerators are no longer authored in XAML — every
    /// <c>InputGestureText</c> is a <c>{cmd:ChordText &lt;id&gt;}</c>
    /// extension that reads the table, which is what PINV-5 always
    /// claimed and what codex found to be false. This scrape therefore
    /// reads the ids and asserts each names a real, chorded row: the
    /// markup extension throws at parse time on a bad id, and this makes
    /// the same failure visible without launching the app.
    /// </remarks>
    private static HashSet<string> MenuGestureStrings()
    {
        XDocument document = XDocument.Load(Path.Combine(SourceRoot(), "MainWindow.xaml"));
        string[] accelerators = document.Descendants()
            .Select(element => element.Attribute("InputGestureText")?.Value)
            .Where(value => !string.IsNullOrEmpty(value))
            .Select(value => value!)
            .ToArray();

        // Guard against a scrape that quietly matches nothing.
        Assert.NotEmpty(accelerators);

        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (string accelerator in accelerators)
        {
            Match reference = Regex.Match(
                accelerator, @"^\{cmd:ChordText\s+([A-Za-z0-9_.]+)\}$");
            Assert.True(
                reference.Success,
                $"menu accelerator '{accelerator}' is authored literally. "
                + "Accelerators resolve from the chord table (PINV-5) — use "
                + "InputGestureText=\"{cmd:ChordText <id>}\".");

            string id = reference.Groups[1].Value;
            ChordTableEntry row = ChordTable.Find(id)
                ?? throw new Xunit.Sdk.XunitException(
                    $"menu accelerator references '{id}', which has no chord-table row.");
            Assert.True(
                row.WindowsChord is not null,
                $"menu accelerator references '{id}', which has a row but no chord.");
            chords.Add(row.WindowsChord!);
        }

        return chords;
    }

    /// <summary>
    /// Chords the shipping sources deliver, keyed by the scope they are
    /// live in — the expected side of the scoped comparison, so it can
    /// disagree with the table.
    /// </summary>
    private static Dictionary<ChordScope, HashSet<string>> ScopedProductionChords() =>
        new()
        {
            [ChordScope.PropertyRow] = PropertyRowChords(),
            [ChordScope.Splitter] = SplitterChords(),
            [ChordScope.Reading] = ReadingNavigatorChords()
                .Union(ReadingHeadingLevelChords())
                .Union(ReadingMathRequestChords())
                .ToHashSet(System.StringComparer.Ordinal),
            [ChordScope.Grid] = GridGestureChords(),
            [ChordScope.Palette] = PaletteChords(),
            [ChordScope.QuickOpen] = QuickOpenChords(),
            [ChordScope.SearchOverlay] = SearchOverlayChords(),
            [ChordScope.Editor] = EditorChords(),
            [ChordScope.Canvas] = CanvasChords(),
            [ChordScope.Connections] = ConnectionsChords(),
            [ChordScope.Graph] = GraphChords(),
            [ChordScope.FilesTree] = FilesTreeChords(),
            [ChordScope.SidebarFilter] = KeyRouteChords("SidebarFilterTextBox_PreviewKeyDown"),
            [ChordScope.TabStrip] = KeyRouteChords("TabStrip_PreviewKeyDown"),
            [ChordScope.FindInNote] = FindInNoteChords(),
        };

    /// <summary>W7-7 (R-2): the Files rows' own key route,
    /// <c>MainWindow.FilesRows_PreviewKeyDown</c> — flat if-arms, each
    /// naming one key and its EXACT modifier state — compared both ways
    /// against the table's FilesTree rows, so a gesture handled with no
    /// row, or a row nothing delivers, fails here.</summary>
    private static HashSet<string> FilesTreeChords() => KeyRouteChords("FilesRows_PreviewKeyDown");

    /// <summary>A MainWindow key route of flat if-arms, each naming one key
    /// and its EXACT modifier state through a <c>modifiers</c> local — the
    /// Files rows' route and the Files filter field's (W7-7 R-3).</summary>
    private static HashSet<string> KeyRouteChords(string method)
    {
        MethodDeclarationSyntax route =
            CSharpSource.Load("MainWindow.xaml.cs").Method(method);
        AssertLocalMeans(route, "modifiers", "Keyboard.Modifiers");
        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (IfStatementSyntax arm in route.DescendantNodes().OfType<IfStatementSyntax>())
        {
            string[] keys = [.. CSharpSource.KeyNames(arm.Condition)];
            if (keys.Length == 0)
            {
                continue;
            }

            Assert.Single(keys);
            Match exact = Regex.Match(
                CSharpSource.Normalize(arm.Condition), @"modifiers==ModifierKeys\.(\w+)");
            Assert.True(
                exact.Success,
                $"{method} arm `{arm.Condition}` names no exact modifier state; the "
                + "scrape reads `modifiers == ModifierKeys.X` and would misattribute it.");
            chords.Add(Canonical(
                exact.Groups[1].Value == "None" ? null : exact.Groups[1].Value, keys[0]));
        }

        Assert.NotEmpty(chords);
        return chords;
    }

    /// <summary>W7-7 (R-2, OD-2): the Files region's three row gestures
    /// are surface rows in their own scope — the scoped scrape above pins
    /// their delivery both ways — unregistered and claiming no mac
    /// chord (mac's tree multi-selects; its Space is folder
    /// disclosure).</summary>
    [Fact]
    public void FilesTreeRowGesturesAreSurfaceRowsInTheirOwnScope()
    {
        var expected = new Dictionary<string, string>(System.StringComparer.Ordinal)
        {
            ["windows.filesTree.openSelected"] = "Enter",
            ["windows.filesTree.openSelectedInNewTab"] = "Ctrl+Enter",
            ["windows.filesTree.toggleBatchSelection"] = "Space",
        };
        ChordTableEntry[] rows = [.. ChordTable.Entries.Where(row => row.Scope == ChordScope.FilesTree)];
        Assert.Equal(
            expected.Keys.OrderBy(id => id, System.StringComparer.Ordinal),
            rows.Select(row => row.Id).OrderBy(id => id, System.StringComparer.Ordinal));
        foreach (ChordTableEntry row in rows)
        {
            Assert.Equal(expected[row.Id], row.WindowsChord);
            Assert.False(row.IsCommandId);
            Assert.False(row.IsRegistered);
            Assert.Null(row.MacChord);
            Assert.False(string.IsNullOrWhiteSpace(row.Reason));
        }
    }

    /// <summary>W7-7 (R-3, codex PR 2 round 4): Escape in the Files filter
    /// field is a surface row in its own scope — the scoped scrape pins its
    /// delivery both ways — unregistered, claiming no mac chord, and naming
    /// the registered command it runs.</summary>
    [Fact]
    public void FindInNoteKeysAreRowsInTheirOwnScope()
    {
        ChordTableEntry[] bar = ChordTable.Entries.Where(entry => entry.Scope == ChordScope.FindInNote).ToArray();
        Assert.Equal(
            new[]
            {
                ("windows.findInNote.close", "Escape"),
                ("windows.findInNote.next", "Enter"),
                ("windows.findInNote.previous", "Shift+Enter"),
            },
            bar.Select(row => (row.Id, row.WindowsChord!)).OrderBy(pair => pair.Id, System.StringComparer.Ordinal));
        foreach (ChordTableEntry row in bar)
        {
            Assert.False(row.IsCommandId);
            Assert.False(row.IsRegistered);
            Assert.Null(row.MacChord);
            Assert.Contains("FindInNoteBar.Bind", row.Reason, System.StringComparison.Ordinal);
        }

        foreach ((string id, string chord) in new[]
        {
            (ChordTable.Ids.EditorFindNext, "Ctrl+G"),
            (ChordTable.Ids.EditorFindPrevious, "Ctrl+Shift+G"),
        })
        {
            ChordTableEntry row = RequireRow(id);
            Assert.True(row.IsCommandId);
            Assert.True(row.IsRegistered);
            Assert.Equal(ChordScope.Global, row.Scope);
            Assert.Equal(chord, row.WindowsChord);
            Assert.Null(row.MacChord);
        }

        // The G bindings are the routed commands (a {Binding ...} would
        // swallow the key when it cannot act), with no gestures of their own.
        string window = File.ReadAllText(Path.Combine(SourceRoot(), "MainWindow.xaml"));
        Assert.Contains(
            "<KeyBinding Key=\"G\" Modifiers=\"Control\" Command=\"{x:Static local:FindInNoteKeyRoute.FindNext}\" />",
            window,
            System.StringComparison.Ordinal);
        Assert.Contains(
            "<KeyBinding Key=\"G\" Modifiers=\"Control+Shift\" Command=\"{x:Static local:FindInNoteKeyRoute.FindPrevious}\" />",
            window,
            System.StringComparison.Ordinal);
        Assert.Empty(FindInNoteKeyRoute.FindNext.InputGestures);
        Assert.Empty(FindInNoteKeyRoute.FindPrevious.InputGestures);

        // The editor scope keeps its one Escape row; nothing else in it
        // shares a chord with the bar's rows.
        Assert.Equal(
            new[] { "windows.editor.closePopover" },
            ChordTable.Entries
                .Where(entry => entry.Scope == ChordScope.Editor
                    && bar.Any(barRow => string.Equals(barRow.WindowsChord, entry.WindowsChord, System.StringComparison.OrdinalIgnoreCase)))
                .Select(entry => entry.Id)
                .ToArray());
        Assert.Empty(KeyBindingChords("FindInNoteBar.xaml"));
    }

    [Fact]
    public void SidebarFilterClearIsASurfaceRowInItsOwnScope()
    {
        ChordTableEntry row = Assert.Single(ChordTable.Entries, entry => entry.Scope == ChordScope.SidebarFilter);
        Assert.Equal("windows.sidebarFilter.clear", row.Id);
        Assert.Equal("Escape", row.WindowsChord);
        Assert.False(row.IsCommandId);
        Assert.False(row.IsRegistered);
        Assert.Null(row.MacChord);
        Assert.Contains(ChordTable.Ids.SidebarClearFilter, row.Reason, System.StringComparison.Ordinal);
    }

    /// <summary>WB-22 (#1112): the find bar's own keys, scraped from
    /// <c>FindInNoteBar.Bind</c> (the <see cref="GraphChords"/> shape).</summary>
    private static HashSet<string> FindInNoteChords()
    {
        MethodDeclarationSyntax bind = CSharpSource.Load("FindInNoteBar.xaml.cs").Method("Bind");
        var listed = new List<string>();
        foreach (InvocationExpressionSyntax call in bind.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation => invocation.Expression is IdentifierNameSyntax
            {
                Identifier.ValueText: "AddChord",
            })
            .Where(invocation => invocation.ArgumentList.Arguments.Count == 3))
        {
            Assert.True(
                call.ArgumentList.Arguments[0].Expression is MemberAccessExpressionSyntax key
                && CSharpSource.Normalize(key.Expression) == "Key",
                $"find-bar chord `{call}` does not name its key as `Key.X`; the scrape "
                + "reads that form and would silently skip this one.");
            var keyAccess = (MemberAccessExpressionSyntax)call.ArgumentList.Arguments[0].Expression;
            string modifiers = CSharpSource
                .Normalize(call.ArgumentList.Arguments[1].Expression)
                .Replace("ModifierKeys.", string.Empty, System.StringComparison.Ordinal);
            listed.Add(Canonical(
                modifiers == "None" ? null : modifiers.Replace("|", "+"),
                keyAccess.Name.Identifier.ValueText));
        }
        Assert.Equal(listed.Distinct(System.StringComparer.Ordinal).Count(), listed.Count);
        Assert.True(
            listed.Count >= 3,
            "fewer than three find-bar chords were scraped from FindInNoteBar.Bind; "
            + "the scrape is reading less than the truth.");
        return listed.ToHashSet(System.StringComparer.Ordinal);
    }

    /// <summary>W6-2 PR C (C-11): the graph navigator's map, scraped from
    /// <c>GraphNavigator.Bind</c>'s three-argument <c>AddChord</c> calls as a
    /// LIST asserted duplicate-free — the canvas scrape's shape — and
    /// compared both ways against the table's Graph-scoped rows: Escape in
    /// this slice, Ctrl+Alt+Shift+I with Where-am-I, PR D's four viewport
    /// chords by the same mechanism.</summary>
    private static HashSet<string> GraphChords()
    {
        MethodDeclarationSyntax bind =
            CSharpSource.Load("Graph", "GraphNavigator.cs").Method("Bind");
        var listed = new List<string>();
        foreach (InvocationExpressionSyntax call in bind.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation => invocation.Expression is IdentifierNameSyntax
            {
                Identifier.ValueText: "AddChord",
            })
            .Where(invocation => invocation.ArgumentList.Arguments.Count == 3))
        {
            Assert.True(
                call.ArgumentList.Arguments[0].Expression
                    is MemberAccessExpressionSyntax key
                && CSharpSource.Normalize(key.Expression) == "Key",
                $"graph chord `{call}` does not name its key as `Key.X`; the "
                + "scrape reads that form and would silently skip this one.");
            var keyAccess = (MemberAccessExpressionSyntax)
                call.ArgumentList.Arguments[0].Expression;
            string modifiers = CSharpSource
                .Normalize(call.ArgumentList.Arguments[1].Expression)
                .Replace("ModifierKeys.", string.Empty, System.StringComparison.Ordinal);
            listed.Add(Canonical(
                modifiers == "None" ? null : modifiers.Replace("|", "+"),
                keyAccess.Name.Identifier.ValueText));
        }
        Assert.Equal(listed.Distinct(System.StringComparer.Ordinal).Count(), listed.Count);
        Assert.True(
            listed.Count >= 1,
            "no graph chord was scraped from GraphNavigator.Bind; the scrape is "
            + "reading less than the truth.");
        return listed.ToHashSet(System.StringComparer.Ordinal);
    }

    /// <summary>The Connections leaf's key routes, EVERY branch (W6-2 PR B2,
    /// B2-4; W7-7 R-13; #1273, contract 39 P12, P13(c), N-3): Back's chord
    /// from <c>IsTheBackChord</c>'s expression, and the tree's chords from
    /// its <c>TreeChords</c> table — each entry's key, its modifier SET and
    /// the row it names, which must be this scope's row for exactly that
    /// chord. No other road reaches the leaf: every <c>Key.X</c> and
    /// <c>ModifierKeys.X</c> in the view sits in one of those two, in the
    /// handlers' <c>Key.System</c> unwrap, or in a <c>TreeKeyFor</c>
    /// lookup's arguments; <c>OnTreeKeyDown</c> hands the live modifiers to
    /// the tree's owner, whose only reading of the key is the one
    /// <c>TreeKeyFor</c> lookup it switches on. A branch added anywhere else
    /// fails here, naming its line; the exact match is
    /// <c>ConnectionsLeafViewTests</c>' theory.</summary>
    private static HashSet<string> ConnectionsChords()
    {
        CSharpSource view = CSharpSource.Load("Graph", "ConnectionsLeafView.cs");
        MethodDeclarationSyntax back = view.Method("IsTheBackChord");
        MemberAccessExpressionSyntax[] accesses = [.. back.DescendantNodes().OfType<MemberAccessExpressionSyntax>()];
        string[] keys = [.. accesses
            .Where(access => CSharpSource.Normalize(access.Expression) == "Key")
            .Select(access => access.Name.Identifier.ValueText)];
        string[] modifiers = [.. accesses
            .Where(access => CSharpSource.Normalize(access.Expression) == "ModifierKeys")
            .Select(access => access.Name.Identifier.ValueText)];
        Assert.Single(keys);
        Assert.NotEmpty(modifiers);
        var delivered = new List<string> { Canonical(string.Join("+", modifiers), keys[0]) };

        // The tree's table: each entry a chord and the row that declares it.
        VariableDeclaratorSyntax table = Assert.Single(
            view.Root.DescendantNodes().OfType<VariableDeclaratorSyntax>(),
            declarator => declarator.Identifier.ValueText == "TreeChords");
        TupleExpressionSyntax[] entries = [.. table.Initializer!.Value.DescendantNodes().OfType<TupleExpressionSyntax>()];
        Assert.NotEmpty(entries);
        foreach (TupleExpressionSyntax entry in entries)
        {
            Assert.Equal(4, entry.Arguments.Count);
            string id = Assert.IsType<LiteralExpressionSyntax>(entry.Arguments[0].Expression).Token.ValueText;
            string key = Assert.Single(CSharpSource.KeyNames(entry.Arguments[1].Expression));
            string set = CSharpSource.Normalize(entry.Arguments[2].Expression)
                .Replace("ModifierKeys.", string.Empty, System.StringComparison.Ordinal)
                .Replace("|", "+", System.StringComparison.Ordinal);
            string chord = Canonical(set == "None" ? null : set, key);
            ChordTableEntry row = RequireRow(id);
            Assert.True(
                row.Scope == ChordScope.Connections && row.WindowsChord == chord,
                $"TreeChords delivers {chord} as {id}, whose row declares {row.WindowsChord} in {row.Scope} scope.");
            delivered.Add(chord);
        }
        Assert.Equal(delivered.Count, delivered.Distinct(System.StringComparer.Ordinal).Count());

        // No other road: every key or modifier the view names is declared.
        foreach (MemberAccessExpressionSyntax access in view.Root.DescendantNodes()
            .OfType<MemberAccessExpressionSyntax>()
            .Where(access => CSharpSource.Normalize(access.Expression) is "Key" or "ModifierKeys"))
        {
            bool declared = access.Ancestors().Contains(back)
                || access.Ancestors().Contains(table)
                || (CSharpSource.Normalize(access) == "Key.System"
                    && access.Parent is BinaryExpressionSyntax { Parent: ConditionalExpressionSyntax unwrap }
                    && CSharpSource.Normalize(unwrap) == "e.Key==Key.System?e.SystemKey:e.Key")
                || access.Ancestors().OfType<InvocationExpressionSyntax>()
                    .Any(call => CSharpSource.Normalize(call.Expression) == "TreeKeyFor");
            Assert.True(
                declared,
                $"ConnectionsLeafView.cs:{access.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: "
                + $"{access} decides a key outside TreeChords and IsTheBackChord — a chord the table does not declare.");
        }

        // The route: the view's constructor subscribes the tree's KeyDown to
        // the handler (#1273 review — the handler's body is nothing if no
        // event reaches it, and nothing unsubscribes it), the handler hands
        // the live modifiers to the owner, and the owner's one reading of the
        // key is the lookup it switches on.
        ConstructorDeclarationSyntax construction = Assert.Single(
            view.Root.DescendantNodes().OfType<ConstructorDeclarationSyntax>(),
            constructor => constructor.Identifier.ValueText == "ConnectionsLeafView");
        Assert.Single(
            construction.DescendantNodes().OfType<AssignmentExpressionSyntax>(),
            assignment => CSharpSource.Normalize(assignment) == "_tree.KeyDown+=OnTreeKeyDown");
        Assert.DoesNotContain(
            view.Root.DescendantNodes().OfType<AssignmentExpressionSyntax>(),
            assignment => CSharpSource.Normalize(assignment.Left) == "_tree.KeyDown"
                && assignment.OperatorToken.ValueText != "+=");
        InvocationExpressionSyntax toOwner = Assert.Single(
            view.Method("OnTreeKeyDown").DescendantNodes().OfType<InvocationExpressionSyntax>(),
            call => CSharpSource.Normalize(call.Expression) == "TryHandleTreeKey");
        Assert.Equal(
            ["e.Key==Key.System?e.SystemKey:e.Key", "Keyboard.Modifiers"],
            toOwner.ArgumentList.Arguments.Select(argument => CSharpSource.Normalize(argument.Expression)));
        MethodDeclarationSyntax owner = view.Method("TryHandleTreeKey");
        InvocationExpressionSyntax lookup = Assert.Single(
            owner.DescendantNodes().OfType<InvocationExpressionSyntax>(),
            call => CSharpSource.Normalize(call.Expression) == "TreeKeyFor");
        Assert.Equal(
            ["key", "modifiers"],
            lookup.ArgumentList.Arguments.Select(argument => CSharpSource.Normalize(argument.Expression)));
        Assert.IsType<SwitchStatementSyntax>(lookup.Parent);
        Assert.Equal(
            2,
            owner.Body!.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Count(name => name.Identifier.ValueText is "key" or "modifiers"));
        return delivered.ToHashSet(System.StringComparer.Ordinal);
    }

    /// <summary>W6-2 PR B2, B2-4 / B2D-3: Back is a registered graph row in
    /// its own Connections scope — the mac's ⌘[ as Ctrl+[ — with its
    /// divergence recorded; the registrar resolves it (drift test 1 walks
    /// the palette), and no menu item backs it by design.</summary>
    [Fact]
    public void ConnectionsBackIsARegisteredConnectionsScopedRow()
    {
        ChordTableEntry row = ChordTable.Entries.Single(entry => entry.Id == ChordTable.Ids.GraphConnectionsBack);
        Assert.Equal("Connections: Back", row.Label);
        Assert.Equal(uniffi.slate_uniffi.CommandSection.Graph, row.Section);
        Assert.Equal("⌘[", row.MacChord);
        Assert.Equal("Ctrl+[", row.WindowsChord);
        Assert.Equal(ChordScope.Connections, row.Scope);
        Assert.True(row.IsRegistered);
        // The chord follows the ⌘→Ctrl rule; the modifier-matching
        // divergence (B2-D11) is the key owner's, recorded in the contracts.
        Assert.Null(row.Divergence);
        // The scope's rows: Back and the tree's four chords (W7-7 R-13's
        // new-tab activation; #1273's Enter and the two group jumps).
        Assert.Equal(
            new[]
            {
                ChordTable.Ids.GraphConnectionsBack,
                "windows.connections.activate",
                "windows.connections.openInNewTab",
                "windows.connections.previousGroup",
                "windows.connections.nextGroup",
            },
            ChordTable.Entries.Where(entry => entry.Scope == ChordScope.Connections).Select(entry => entry.Id).ToArray());
        Assert.DoesNotContain(ChordTable.Entries, entry => entry.WindowsChord == "Ctrl+[" && entry.Scope != ChordScope.Connections);
    }

    /// <summary>W7-7 R-13 (#1257) and #1273 (contract 39 P12, N-1, N-3):
    /// the tree's chords are chord-only rows in the Connections scope —
    /// delivered by the tree's own key handler (the scope scrape above
    /// reads its table) — spoken through <c>NavigationHelp</c> from the
    /// table's derivation. Enter and Ctrl+Enter record no mac chord: the
    /// mac's Return and ⌘Return are its panel's keys, not catalog commands,
    /// and the mac column has no word for the Return glyph (the Quick Open
    /// rows' precedent); the group jumps are the mac's ⌥↑ / ⌥↓ by the
    /// rule.</summary>
    [Theory]
    [InlineData("windows.connections.activate", "Enter", null, "Enter")]
    [InlineData("windows.connections.openInNewTab", "Ctrl+Enter", null, "Control Enter")]
    [InlineData("windows.connections.previousGroup", "Alt+Up", "⌥↑", "Alt Up Arrow")]
    [InlineData("windows.connections.nextGroup", "Alt+Down", "⌥↓", "Alt Down Arrow")]
    public void TheConnectionsTreesChordsAreChordOnlyRowsSpokenThroughNavigationHelp(
        string id, string chord, string? mac, string spoken)
    {
        ChordTableEntry row = RequireRow(id);
        Assert.False(row.IsCommandId);
        Assert.False(row.IsRegistered);
        Assert.Equal(chord, row.WindowsChord);
        Assert.Equal(ChordScope.Connections, row.Scope);
        Assert.Equal(mac, row.MacChord);
        Assert.Null(row.Divergence);
        Assert.False(string.IsNullOrWhiteSpace(row.Reason));
        Assert.Equal(spoken, row.WindowsSpoken);
        Assert.Equal(spoken, NavigationHelp.Spoken(id));
    }

    /// <summary>
    /// Scopes with no source scrape, and why. Every entry is reverse-
    /// direction coverage this suite does not provide.
    /// </summary>
    private static readonly Dictionary<ChordScope, string> ScopesWithoutAProductionScrape =
        new()
        {
            [ChordScope.None] = "no chord to deliver.",
            [ChordScope.Global] = "checked in both directions below, against "
                + "MainWindow.xaml's KeyBindings plus the imperative allow-list.",
        };

    /// <summary>
    /// Adding a scope must be a decision, not a silent exemption.
    /// </summary>
    [Fact]
    public void EveryScopeIsEitherScrapedFromProductionOrDispositioned()
    {
        foreach (ChordScope scope in System.Enum.GetValues<ChordScope>())
        {
            Assert.True(
                ScopedProductionChords().ContainsKey(scope)
                    ^ ScopesWithoutAProductionScrape.ContainsKey(scope),
                $"{scope} must have exactly one of a production scrape or a "
                + "recorded reason for lacking one. A new scope with neither "
                + "would be checked table-against-table, which proves nothing.");
        }

        foreach ((ChordScope scope, string reason) in ScopesWithoutAProductionScrape)
        {
            Assert.False(
                string.IsNullOrWhiteSpace(reason),
                $"{scope} is exempt from the source scrape with no reason given.");
        }
    }

    /// <summary>
    /// The palette overlay's own key route.
    /// </summary>
    /// <remarks>
    /// The first version of this list exempted Palette on the grounds that
    /// its handler "carries selection logic rather than a scrapable gesture
    /// list". That was not true of the code —
    /// <c>HandleCommandPaletteKey</c> is a flat switch — and it would have
    /// left the one surface W5-1 actually adds as the only scope checked
    /// table-against-table.
    /// </remarks>
    private static HashSet<string> PaletteChords() =>
        UnmodifiedSwitchKeys("MainWindow.Palette.cs", "HandleCommandPaletteKey");

    /// <summary>
    /// The search overlay's own key route (W5-2) — a flat unmodified
    /// switch like the palette's, and scraped the same way so a key
    /// added to <c>HandleSearchOverlayKey</c> without a table row fails
    /// here in both directions.
    /// </summary>
    private static HashSet<string> SearchOverlayChords() =>
        UnmodifiedSwitchKeys("MainWindow.Search.cs", "HandleSearchOverlayKey");

    /// <summary>
    /// The editor's own key route: <c>SlateTextEditor.OnPreviewKeyDown</c>.
    /// </summary>
    /// <remarks>
    /// This scope was exempted with the reason "AvalonEdit's own key
    /// handling, which is a third-party control's and not ours to scrape".
    /// Codex found that false — Ctrl+E, Ctrl+Enter and Escape are all
    /// handled by Slate's own <c>OnPreviewKeyDown</c> override. That was
    /// the third untrue rationale in this list, so the list is now down to
    /// the two entries that are structural rather than prose: Global,
    /// which has its own both-direction check, and None, which has no
    /// chord.
    /// </remarks>
    private static HashSet<string> EditorChords()
    {
        MethodDeclarationSyntax route =
            CSharpSource.Load("SlateTextEditor.cs").Method("OnPreviewKeyDown");

        // The Ctrl+ prefix below rests entirely on these two locals meaning
        // what their names say. Read through their declarations, so an
        // inverted definition fails rather than quietly making the prefix
        // a lie.
        AssertLocalMeans(
            route,
            "controlGesture",
            "(modifiers&ModifierKeys.Control)==ModifierKeys.Control");
        AssertLocalMeans(
            route,
            "hasConflictingModifier",
            "(modifiers&(ModifierKeys.Alt|ModifierKeys.Shift|ModifierKeys.Windows))"
            + "!=ModifierKeys.None");

        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (IfStatementSyntax arm in route.DescendantNodes().OfType<IfStatementSyntax>())
        {
            if (CSharpSource.KeyNames(arm.Condition).FirstOrDefault() is not string key)
            {
                continue;
            }

            if (CSharpSource.References(arm.Condition, "controlGesture"))
            {
                chords.Add(Canonical("Control", key));
            }
            else if (CSharpSource.Normalize(arm.Condition)
                .Contains("modifiers==ModifierKeys.None", System.StringComparison.Ordinal))
            {
                chords.Add(Canonical(null, key));
            }
        }

        return chords;

    }

    /// <summary>
    /// Quick Open's key route: three bare arms written as <c>if</c>
    /// statements, plus a commit whose target comes from a modifier switch
    /// — every arm of which is a separately advertised chord.
    /// </summary>
    private static HashSet<string> QuickOpenChords()
    {
        MethodDeclarationSyntax route =
            CSharpSource.Load("MainWindow.xaml.cs").Method("HandleQuickSwitcherKey");
        var chords = new HashSet<string>(System.StringComparer.Ordinal);

        foreach (IfStatementSyntax arm in route.DescendantNodes().OfType<IfStatementSyntax>())
        {
            if (CSharpSource.KeyNames(arm.Condition).FirstOrDefault() is string key
                && CSharpSource.Normalize(arm.Condition)
                    .Contains("modifiers==ModifierKeys.None", System.StringComparison.Ordinal))
            {
                chords.Add(Canonical(null, key));
            }
        }

        // Commit is one Enter arm whose destination comes from a switch over
        // the modifiers — every arm of that switch is a separately
        // advertised chord, including the discard, which is the bare Enter.
        SwitchExpressionSyntax[] targets = route.DescendantNodes()
            .OfType<SwitchExpressionSyntax>()
            .Where(switchExpression =>
                CSharpSource.Normalize(switchExpression.GoverningExpression) == "modifiers")
            .ToArray();
        Assert.True(
            targets.Length == 1,
            $"HandleQuickSwitcherKey has {targets.Length} switches over `modifiers`. "
            + "This reads one of them, so the rest go unchecked.");

        IfStatementSyntax commit = targets[0].Ancestors().OfType<IfStatementSyntax>().First();
        Assert.True(
            CSharpSource.KeyNames(commit.Condition).Contains("Enter"),
            "the switch that chooses Quick Open's destination is no longer "
            + "guarded on Enter, so attributing its arms to Enter is unfounded.");

        foreach (SwitchExpressionArmSyntax arm in targets[0].Arms)
        {
            chords.Add(arm.Pattern is DiscardPatternSyntax
                ? "Enter"
                : Canonical(
                    CSharpSource.Normalize(arm.Pattern)
                        .Replace("ModifierKeys.", string.Empty)
                        .Replace("|", "+"),
                    "Enter"));
        }

        return chords;

    }

    /// <summary>
    /// The <c>case Key.X:</c> arms of one method's unmodified switch.
    /// </summary>
    private static HashSet<string> UnmodifiedSwitchKeys(string fileName, string methodName)
    {
        MethodDeclarationSyntax route = CSharpSource.Load(fileName).Method(methodName);
        IfStatementSyntax[] guards = route.DescendantNodes()
            .OfType<IfStatementSyntax>()
            .Where(statement =>
                CSharpSource.Normalize(statement.Condition) == "modifiers==ModifierKeys.None")
            .ToArray();
        Assert.True(
            guards.Length == 1,
            $"{methodName} has {guards.Length} unmodified-chord guards; this "
            + "reads the keys inside exactly one, so any other is unchecked.");

        // Only the labels INSIDE the guard. Reading the whole method would
        // credit a modified arm elsewhere in it as a bare chord.
        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (CaseSwitchLabelSyntax label in guards[0]
            .DescendantNodes().OfType<CaseSwitchLabelSyntax>())
        {
            foreach (string key in CSharpSource.KeyNames(label.Value))
            {
                chords.Add(Canonical(null, key));
            }
        }

        return chords;

    }

    /// <summary>
    /// <c>CanvasNavigator.Bind</c>, where every <c>ChordScope.Canvas</c>
    /// chord is registered (W6-1 PR C, contract C6).
    /// </summary>
    /// <remarks>
    /// The reading navigator's shape, one surface over: a flat list of
    /// <c>AddChord(Key.X, &lt;modifiers&gt;, …)</c> calls, read literally
    /// so a chord handled with no table row — or a row claiming this
    /// scope that nothing delivers — fails in the direction that names
    /// it. The modifier argument is a <c>ModifierKeys</c> expression
    /// rather than a bool, because the canvas mixes bare surface keys
    /// (Down, Escape) with modified ones (Ctrl+F).
    /// </remarks>
    private static HashSet<string> CanvasChords()
    {
        MethodDeclarationSyntax bind =
            CSharpSource.Load("Canvas", "CanvasNavigator.cs").Method("Bind");
        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (InvocationExpressionSyntax call in bind.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation => invocation.Expression is IdentifierNameSyntax
            {
                Identifier.ValueText: "AddChord",
            })
            .Where(invocation => invocation.ArgumentList.Arguments.Count == 3))
        {
            Assert.True(
                call.ArgumentList.Arguments[0].Expression
                    is MemberAccessExpressionSyntax key
                && CSharpSource.Normalize(key.Expression) == "Key",
                $"canvas chord `{call}` does not name its key as `Key.X`; the "
                + "scrape reads that form and would silently skip this one.");
            var keyAccess = (MemberAccessExpressionSyntax)
                call.ArgumentList.Arguments[0].Expression;
            string modifiers = CSharpSource
                .Normalize(call.ArgumentList.Arguments[1].Expression)
                .Replace("ModifierKeys.", string.Empty, System.StringComparison.Ordinal);
            chords.Add(Canonical(
                modifiers == "None" ? null : modifiers.Replace("|", "+"),
                keyAccess.Name.Identifier.ValueText));
        }

        // The guard's own premise: a rename that made the scrape find
        // nothing would otherwise leave the Canvas scope compared against
        // an empty set in one direction and vacuous in the other.
        Assert.True(
            chords.Count >= 8,
            $"only {chords.Count} canvas chords were scraped from CanvasNavigator.Bind; "
            + "PR C ships eight, so the scrape is reading less than the truth.");
        return chords;
    }

    /// <summary>
    /// <c>ReadingNavigator.Bind</c>, where every reading chord is
    /// registered. The constructor only calls it.
    /// </summary>
    private static SyntaxNode NavigatorRegistration() =>
        CSharpSource.Load("Reading", "ReadingNavigator.cs").Method("Bind");

    /// <summary>Every <c>AddChord(...)</c> call under a node.</summary>
    private static IEnumerable<InvocationExpressionSyntax> AddChordCalls(SyntaxNode scope) =>
        scope.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression is IdentifierNameSyntax name
                && name.Identifier.ValueText == "AddChord")
            .Where(call => call.ArgumentList.Arguments.Count >= 2);

    /// <summary>The value of an <c>AddChord</c> call's <c>shift:</c> argument.</summary>
    private static bool ShiftArgument(InvocationExpressionSyntax call)
    {
        ArgumentSyntax shift = call.ArgumentList.Arguments
            .FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == "shift")
            ?? call.ArgumentList.Arguments[1];
        return CSharpSource.Normalize(shift.Expression) == "true";
    }

    /// <summary>
    /// A local must still be declared with the meaning a query depends on.
    /// </summary>
    private static void AssertLocalMeans(
        SyntaxNode scope, string local, string expected)
    {
        VariableDeclaratorSyntax[] declarations = scope.DescendantNodes()
            .OfType<VariableDeclaratorSyntax>()
            .Where(declarator => declarator.Identifier.ValueText == local)
            .ToArray();
        Assert.True(
            declarations.Length == 1,
            $"{local} is declared {declarations.Length} times here; the query "
            + "that depends on its meaning reads one of them.");
        Assert.Equal(
            expected,
            CSharpSource.Normalize(declarations[0].Initializer!.Value));
    }

    /// <summary>
    /// The property-row templates' <c>TextBox.InputBindings</c> — read only
    /// from <c>DataTemplate</c>s bound to <c>PropertyRowViewModel</c>, so a
    /// neighbouring template's Up/Down cannot stand in for a stepper.
    /// </summary>
    private static HashSet<string> PropertyRowChords()
    {
        XDocument document = XDocument.Load(
            Path.Combine(SourceRoot(), "WorkspaceTemplates.xaml"));
        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (XElement template in document.Descendants()
            .Where(element => element.Name.LocalName == "DataTemplate"
                && element.Attribute("DataType")?.Value.Contains(
                    "PropertyRowViewModel", System.StringComparison.Ordinal) == true))
        {
            foreach (XElement binding in template.Descendants()
                .Where(element => element.Name.LocalName == "KeyBinding"))
            {
                if (binding.Attribute("Key")?.Value is { } key)
                {
                    chords.Add(Canonical(binding.Attribute("Modifiers")?.Value, key));
                }
            }
        }

        return chords;
    }

    /// <summary>
    /// <c>WeightedSplitPanel.Thumb_KeyDown</c>'s orientation switch — the
    /// only place a focused splitter thumb reads an arrow.
    /// </summary>
    private static HashSet<string> SplitterChords()
    {
        MethodDeclarationSyntax thumb =
            CSharpSource.Load("WeightedSplitPanel.cs").Method("Thumb_KeyDown");

        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (SwitchExpressionArmSyntax arm in thumb
            .DescendantNodes().OfType<SwitchExpressionArmSyntax>())
        {
            foreach (string key in CSharpSource.KeyNames(arm.Pattern))
            {
                chords.Add(Canonical(null, key));
            }
        }

        return chords;

    }

    /// <summary>
    /// The navigator's generated heading-level chords. The loop bound is
    /// read from the source rather than hard-coded at six, so narrowing the
    /// loop fails the table's rows instead of leaving twelve assertions
    /// green against a shorter reality.
    /// </summary>
    private static HashSet<string> ReadingHeadingLevelChords()
    {
        SyntaxNode register = NavigatorRegistration();
        ForStatementSyntax[] loops = register.DescendantNodes()
            .OfType<ForStatementSyntax>()
            .Where(loop => loop.Declaration is not null
                && loop.Declaration.Variables.Any(v => v.Identifier.ValueText == "level"))
            .ToArray();
        Assert.True(
            loops.Length == 1,
            $"the navigator has {loops.Length} loops over `level`; the heading "
            + "chords below are generated from exactly one.");

        // The bound is read from the loop, so narrowing it to four levels
        // fails the table's twelve rows instead of passing against a
        // shorter reality.
        Assert.True(
            loops[0].Condition is BinaryExpressionSyntax { Right: LiteralExpressionSyntax }
                condition
                && condition.OperatorToken.Text == "<=",
            "the heading-level loop no longer ends at a literal bound, so its "
            + "chords cannot be generated from it. Update this query.");
        int levels = int.Parse(
            ((LiteralExpressionSyntax)((BinaryExpressionSyntax)loops[0].Condition!).Right)
                .Token.ValueText,
            System.Globalization.CultureInfo.InvariantCulture);

        // Both registrations must still exist, and their key argument must
        // still be COMPUTED — a plain Key.X here would mean the loop no
        // longer generates the levels this projects.
        foreach (bool shifted in new[] { false, true })
        {
            Assert.True(
                AddChordCalls(register).Any(call =>
                    call.ArgumentList.Arguments[0].Expression is BinaryExpressionSyntax
                    && ShiftArgument(call) == shifted),
                $"the shift: {(shifted ? "true" : "false")} heading-level "
                + "registration is gone or rewritten; this would otherwise "
                + "invent chords the app no longer delivers.");
        }

        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        for (int level = 1; level <= levels; level++)
        {
            chords.Add($"Ctrl+Alt+{level}");
            chords.Add($"Ctrl+Alt+Shift+{level}");
        }

        return chords;

    }

    private static HashSet<string> ReadingNavigatorChords()
    {
        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (InvocationExpressionSyntax call in AddChordCalls(NavigatorRegistration()))
        {
            // Only the literal Key.X registrations; the computed
            // heading-level ones are projected from their loop instead.
            if (call.ArgumentList.Arguments[0].Expression
                    is not MemberAccessExpressionSyntax access
                || CSharpSource.Normalize(access.Expression) != "Key")
            {
                continue;
            }

            string shift = ShiftArgument(call) ? "Shift+" : string.Empty;
            chords.Add($"Ctrl+Alt+{shift}{access.Name.Identifier.ValueText}");
        }

        // Plan 47 CB-26: the callout pair, Ctrl+Alt+O and Ctrl+Alt+Shift+O.
        Assert.Equal(22, chords.Count);
        return chords;

    }

    /// <summary>#1591 (plan 45 XB-9) and plan 47 CB-20b: the reading view's
    /// math braille chord and its source chord (a formula's or a diagram's),
    /// read from the arms of <c>ReadingNavigator.Surface_PreviewKeyDown</c>
    /// that request them (the braille activation and
    /// <c>TrySpeakSourceAtCaret</c>): each arm's key and its EXACT modifier
    /// state.</summary>
    private static HashSet<string> ReadingMathRequestChords()
    {
        MethodDeclarationSyntax route = CSharpSource.Load("Reading", "ReadingNavigator.cs")
            .Method("Surface_PreviewKeyDown");
        IfStatementSyntax[] arms = route.DescendantNodes()
            .OfType<IfStatementSyntax>()
            .Where(arm => CSharpSource.Invokes(arm.Condition, "_surface.TrySpeakSourceAtCaret")
                || CSharpSource.Normalize(arm.Condition).Contains(
                    "_surface.TryActivateAtCaret(brailleRequested:true)", System.StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, arms.Length);
        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (IfStatementSyntax arm in arms)
        {
            Match exact = Regex.Match(
                CSharpSource.Normalize(arm.Condition),
                @"Keyboard\.Modifiers==(?:\(ModifierKeys\.(\w+)\|ModifierKeys\.(\w+)\)|ModifierKeys\.(\w+))");
            Assert.True(
                exact.Success,
                $"the math request arm `{arm.Condition}` names no exact modifier state.");
            string modifiers = exact.Groups[3].Success
                ? exact.Groups[3].Value
                : $"{exact.Groups[1].Value}+{exact.Groups[2].Value}";
            chords.Add(Canonical(modifiers, Assert.Single(CSharpSource.KeyNames(arm.Condition))));
        }

        Assert.Equal(2, chords.Count);
        return chords;
    }

    /// <summary>#1591 (the plan 45 XB-9 review) and plan 47 CB-20b: with
    /// keyboard focus ON a formula or a diagram (Tab), the caret arms do not
    /// apply, so the route answers the focused element: one arm each, gated on
    /// a first press of Return with that element focused, handing its exact
    /// modifier state to the answer, which picks the request (the source on
    /// Ctrl+Shift+Enter for both).</summary>
    [Fact]
    public void TheFocusedFormulaAndDiagramAreAnsweredOnReturn()
    {
        MethodDeclarationSyntax route = CSharpSource.Load("Reading", "ReadingNavigator.cs")
            .Method("Surface_PreviewKeyDown");
        StatementSyntax[] top = route.Body!.Statements.ToArray();
        // The arms stand at the method's top level, ahead of the caret arms
        // (which apply only while the surface itself has the keys) and ahead
        // of the chord lookup's early return.
        int caretArms = System.Array.FindIndex(top, statement =>
            statement is IfStatementSyntax candidate
            && CSharpSource.Normalize(candidate.Condition).StartsWith("CaretActivationApplies(", System.StringComparison.Ordinal));
        int chordLookup = System.Array.FindIndex(top, statement =>
            CSharpSource.Normalize(statement).Contains("_chords.TryGetValue(", System.StringComparison.Ordinal));
        Assert.True(caretArms > 0 && chordLookup > caretArms, "premise: the route's caret arms and chord lookup were not found");
        foreach ((string element, string answer) in new[]
        {
            ("ReadingMathElement", "_surface.TryAnswerMath"),
            ("ReadingDiagramElement", "_surface.TryAnswerDiagram"),
        })
        {
            int index = System.Array.FindIndex(top, statement =>
                statement is IfStatementSyntax candidate && CSharpSource.Invokes(candidate.Condition, answer));
            Assert.True(index >= 0, $"no top-level arm of the route answers through {answer}");
            Assert.True(index < caretArms, $"the {element} arm comes after the caret arms, where it never runs");
            var arm = (IfStatementSyntax)top[index];
            // One conjunction of exactly these terms, so no term can be
            // negated, or-ed away or dropped.
            string[] terms = Conjuncts(arm.Condition).Select(term => CSharpSource.Normalize(term)).ToArray();
            Assert.Equal(4, terms.Length);
            Assert.Equal("key==Key.Return", terms[0]);
            Assert.Equal("!HeldKey.IsRepeating(e)", terms[1]);
            Assert.StartsWith($"Keyboard.FocusedElementis{element}", terms[2], System.StringComparison.Ordinal);
            Assert.StartsWith($"{answer}(", terms[3], System.StringComparison.Ordinal);
            Assert.EndsWith(",Keyboard.Modifiers)", terms[3], System.StringComparison.Ordinal);
            Assert.Equal(
                new[] { "e.Handled=true;", "return;" },
                ((BlockSyntax)arm.Statement).Statements.Select(statement => CSharpSource.Normalize(statement)).ToArray());
        }

        static IEnumerable<ExpressionSyntax> Conjuncts(ExpressionSyntax expression) =>
            expression is BinaryExpressionSyntax both && both.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.LogicalAndExpression)
                ? Conjuncts(both.Left).Concat(Conjuncts(both.Right))
                : new[] { expression };
    }

    private static HashSet<string> GridGestureChords()
    {
        CSharpSource grid = CSharpSource.Load("Grids", "AccessibleDataGrid.cs");
        var chords = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (ObjectCreationExpressionSyntax gesture in grid.Root
            .DescendantNodes()
            .OfType<ObjectCreationExpressionSyntax>()
            .Where(creation => creation.Type is IdentifierNameSyntax type
                && type.Identifier.ValueText == "KeyGesture"))
        {
            ArgumentSyntax[] arguments = gesture.ArgumentList!.Arguments.ToArray();
            Assert.True(arguments.Length >= 2, $"KeyGesture {gesture} has no modifiers.");
            chords.Add(Canonical(
                CSharpSource.Normalize(arguments[1].Expression)
                    .Replace("ModifierKeys.", string.Empty)
                    .Replace("|", "+"),
                CSharpSource.KeyNames(arguments[0].Expression).Single()));
        }

        Assert.Equal(2, chords.Count);
        return chords;
    }

    /// <summary>WPF's <c>Key</c> / <c>Modifiers</c> spellings → the table's
    /// canonical chord string.</summary>
    private static string Canonical(string? modifiers, string key)
    {
        string[] tokens = (modifiers ?? string.Empty)
            .Split('+', System.StringSplitOptions.RemoveEmptyEntries)
            .Select(token => token.Trim())
            .ToArray();
        var parts = new List<string>(4);
        if (tokens.Contains("Control"))
        {
            parts.Add("Ctrl");
        }

        if (tokens.Contains("Alt"))
        {
            parts.Add("Alt");
        }

        if (tokens.Contains("Shift"))
        {
            parts.Add("Shift");
        }

        parts.Add(key switch
        {
            "Oem5" => "\\",
            "OemOpenBrackets" => "[",
            "OemCloseBrackets" => "]",
            "OemPlus" => "=",
            "OemMinus" => "-",
            "OemComma" => ",",
            "OemPeriod" => ".",
            "Return" => "Enter",
            "Back" => "Backspace",
            // The digit row: WPF spells them D0–D9; the table speaks
            // the digit (§D D14's viewport rows are the first users).
            "D0" => "0",
            "D1" => "1",
            "D2" => "2",
            _ => key,
        });
        return string.Join("+", parts);
    }

    private static string ChordsPath() =>
        Path.Combine(RepoRoot(), "apps", "slate-windows", "chords.json");

    private static string SourceRoot() =>
        Path.Combine(RepoRoot(), "apps", "slate-windows", "src", "SlateWindows");

    private static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Cargo.toml")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Could not locate repository root.");
    }

    /// <summary>§D D14 / obligation ID-8: the viewport binding record
    /// is the ONE authority — every binding names a chord row that
    /// exists and registers, a navigator member that exists, and a
    /// resolver that resolves; and every viewport chord row appears in
    /// exactly one binding. A row cannot register without a delivery
    /// member, and cannot deliver except through the member its row
    /// names.</summary>
    [Fact]
    public void TheViewportBindingRecordIsTheOneAuthority()
    {
        var bindings = SlateCommandRegistrar.CanvasViewportBindings;
        string[] viewportIds =
        [
            ChordTable.Ids.CanvasZoomIn,
            ChordTable.Ids.CanvasZoomOut,
            ChordTable.Ids.CanvasActualSize,
            ChordTable.Ids.CanvasFitCanvas,
            ChordTable.Ids.CanvasZoomToSelection,
        ];
        Assert.Equal(
            viewportIds.OrderBy(id => id, StringComparer.Ordinal),
            bindings.Select(binding => binding.Id)
                .OrderBy(id => id, StringComparer.Ordinal));
        foreach ((string id, string member, _) in bindings)
        {
            ChordTableEntry row = Assert.Single(
                ChordTable.Entries, entry => entry.Id == id);
            Assert.True(
                row.IsRegistered,
                $"the binding for {id} names a row the bridge never registers.");
            Assert.True(
                typeof(SlateWindows.Canvas.CanvasNavigator).GetMethod(
                    member,
                    System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.Instance) is not null,
                $"the binding for {id} names navigator member {member}, "
                + "which does not exist — the record would be resolving to "
                + "a ghost.");
            Assert.True(
                SlateCommandRegistrar.ResolvableIds.Contains(id),
                $"the binding for {id} did not reach the resolver map.");
        }
    }
}
