// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SlateWindows.Canvas;
using SlateWindows.Panels;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W7-7 PR 4b round 3 (codex r2 F3; R-5 (h), "a removed row's keys come back
/// to the rows they were in"): the Properties header rebuilds its lists under
/// the keys. Remove on a list item rebuilds the row's items
/// (<see cref="PropertyRowViewModel.Items"/>, RebuildItems), and every
/// committed edit — Enter, the boolean switch — republishes every row
/// (<see cref="NotePropertiesViewModel.Rows"/>, PublishProperties). The keys
/// went out of the header, to the note's editor body, the editor region's
/// landing. They land back in the header, on the same place — the same
/// item's control, clamped; the same property's control — in one focus
/// change. The shipped window, shown, over a markdown note with properties.
/// </summary>
public sealed class PropertiesLandingTests
{
    private const string Note =
        "---\ncolors: [red, green, blue]\nsolo: [only]\ntitle: Hello\ndone: false\n---\nThe body.\n";

    /// <summary>The same with two properties that are one text each.</summary>
    private const string TwoTexts =
        "---\ncolors: [red, green, blue]\nsolo: [only]\ntitle: Hello\nauthor: Ann\n---\nThe body.\n";

    /// <summary>The refusal a press on a property's Save, or in its field, says while the row is
    /// saving (WorkspaceViewModel.AnnounceWriteInFlightRefusal).</summary>
    private const string WaitForTheSave = "Wait for the current save to finish.";

    /// <summary>Remove on the first, middle and last item: the keys land on
    /// the Remove of the item now at that place — the last one when the last
    /// went.</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    public void RemovingAListItemLandsOnTheRemoveNowInItsPlace(int removed, int landed) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        NotePropertiesViewModel properties = OpenProperties(host);
        ButtonBase remove = ItemControl<ButtonBase>(host, "colors", removed, item => item.RemoveCommand);
        Assert.True(remove.Focus(), "premise: the item's Remove refused the keys");
        List<IInputElement> changes = host.RecordFocusChanges();

        Click(remove);
        PumpedDispatcher.Drain();

        PropertyRowViewModel colors = Row(properties, "colors");
        Assert.Equal(2, colors.Items.Count);
        var now = Assert.IsAssignableFrom<ButtonBase>(Keyboard.FocusedElement);
        var item = Assert.IsType<PropertyListItemViewModel>(now.DataContext);
        Assert.Same(colors, item.Row);
        Assert.Equal(landed, item.Index);
        Assert.Same(item.RemoveCommand, now.Command);
        Assert.Single(changes);
    });

    /// <summary>Remove on the only item: the keys land on the row's Add
    /// item.</summary>
    [Fact]
    public void RemovingTheOnlyItemLandsOnAddItem() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        NotePropertiesViewModel properties = OpenProperties(host);
        ButtonBase remove = ItemControl<ButtonBase>(host, "solo", 0, item => item.RemoveCommand);
        Assert.True(remove.Focus(), "premise: the item's Remove refused the keys");
        List<IInputElement> changes = host.RecordFocusChanges();

        Click(remove);
        PumpedDispatcher.Drain();

        PropertyRowViewModel solo = Row(properties, "solo");
        Assert.Empty(solo.Items);
        var now = Assert.IsAssignableFrom<ButtonBase>(Keyboard.FocusedElement);
        Assert.Same(solo.AddItemCommand, now.Command);
        Assert.Single(changes);
    });

    /// <summary>Enter in a property's editor commits it, and the write's
    /// refresh republishes every row: the keys land on the same property's
    /// editor.</summary>
    [Fact]
    public void AnEnterCommitLandsOnTheSamePropertysEditor() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        NotePropertiesViewModel properties = OpenProperties(host);
        PropertyRowViewModel title = Row(properties, "title");
        TextBox editor = RowControl<TextBox>(host, title);
        Assert.True(editor.Focus(), "premise: the title's editor refused the keys");
        editor.Text = "Hello there";
        List<IInputElement> changes = host.RecordFocusChanges();

        title.CommitCommand.Execute(null);
        AwaitRepublished(properties, title);

        var now = Assert.IsType<TextBox>(Keyboard.FocusedElement);
        var fresh = Assert.IsType<PropertyRowViewModel>(now.DataContext);
        Assert.NotSame(title, fresh);
        Assert.Equal("title", fresh.KeyIdentity);
        Assert.Equal("Hello there", now.Text);
        Assert.Single(changes);
    });

    /// <summary>Save's press sends the keys to the same property's editor, and the write's
    /// refresh then republishes every row: the keys stay on the editor through the republish,
    /// never on the header, the window or the note's body, and Save never goes off with them on
    /// it. Plan 47 CB-17b (#1866, CD11) moved them at the press. Plan 47 CB-46 (#2040 (a)) keeps
    /// Save on through its write, so this fact no longer needs Save to go off;
    /// SaveStaysOnFromItsPressUntilTheRepublish witnesses the style's default. Save by the peer's
    /// Invoke, on the real window with the sidebar attached.</summary>
    [Fact]
    public void ASaveClickLandsOnTheSamePropertysEditor() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        NotePropertiesViewModel properties = OpenProperties(host);
        PropertyRowViewModel title = Row(properties, "title");
        RowControl<TextBox>(host, title).Text = "Hello there";
        host.Settle();
        var save = (Button)ShownShell.Descendants(host.Shell).OfType<ButtonBase>()
            .Single(button => button.IsVisible && ReferenceEquals(button.DataContext, title) && ReferenceEquals(button.Command, title.CommitCommand));
        object rowTemplate = save.FindResource("PropertyRowTemplate");
        Assert.True(IsAPartOf(save, rowTemplate), "premise: this Save is not the row template's Save");
        Assert.True(save.IsEnabled && save.Focus(), "premise: PropertyRowTemplate's Save refused the keys");
        List<IInputElement> changes = host.RecordFocusChanges();
        bool writeInFlight = false;
        title.PropertyChanged += (_, e) => writeInFlight |= e.PropertyName == nameof(PropertyRowViewModel.WriteInFlight) && title.WriteInFlight;

        List<string> offUnder = KeysFirstRecorder.DisabledWithTheKeysInside(save, () =>
        {
            ((IInvokeProvider)new ButtonAutomationPeer(save).GetPattern(PatternInterface.Invoke)).Invoke();
            AwaitRepublished(properties, title);
        });

        Assert.True(offUnder.Count == 0, $"Save went off with the keys on {string.Join(", ", offUnder)}");
        Assert.True(writeInFlight, "premise: Save's write never went in flight");
        var now = Assert.IsType<TextBox>(Keyboard.FocusedElement);
        var fresh = Assert.IsType<PropertyRowViewModel>(now.DataContext);
        Assert.Equal("title", fresh.KeyIdentity);
        Assert.Equal("Hello there", now.Text);
        Assert.All(changes, change => Assert.IsType<TextBox>(change));
    });

    /// <summary>Plan 47 CB-17b (#1866, CD11): Save against a note written elsewhere meets the
    /// conflict question, and Keep Mine sends the same write again against the disk's hash:
    /// that write goes in flight with the keys still on Save, and they go to the property's
    /// editor, as at a first press. Save never goes off with them on it (plan 47 CB-46, #2040
    /// (a): it stays on through its write). Save by the peer's Invoke; the window's
    /// box is the workspace's PropertyConflictDialog seam answering Keep Mine.</summary>
    [Fact]
    public void KeepMineAfterAConflictLetsTheKeysLeaveSaveFirst() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        NotePropertiesViewModel properties = OpenProperties(host);
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        _ = host.Session.SaveText("a.md", Note + "\nWritten elsewhere.\n", tab.SavedContentHash);
        PropertyRowViewModel before = Row(properties, "title");
        properties.RefreshProperties();
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => !properties.IsLoading
                    && properties.Rows.FirstOrDefault(row => row.KeyIdentity == "title") is { } fresh
                    && !ReferenceEquals(fresh, before),
                TimeSpan.FromSeconds(30)),
            "premise: the refresh never republished the rows");
        host.Settle();
        PropertyRowViewModel title = Row(properties, "title");
        Assert.NotEqual(tab.SavedContentHash, title.ContentHash);
        RowControl<TextBox>(host, title).Text = "Hello there";
        host.Settle();
        int conflicts = 0;
        host.Workspace.PropertyConflictDialog = (_, _, keepMine, _) =>
        {
            conflicts++;
            keepMine();
        };
        var save = (Button)ShownShell.Descendants(host.Shell).OfType<ButtonBase>()
            .Single(button => button.IsVisible && ReferenceEquals(button.DataContext, title) && ReferenceEquals(button.Command, title.CommitCommand));
        Assert.True(save.IsEnabled && save.Focus(), "premise: Save refused the keys");

        List<string> offUnder = KeysFirstRecorder.DisabledWithTheKeysInside(save, () =>
        {
            ((IInvokeProvider)new ButtonAutomationPeer(save).GetPattern(PatternInterface.Invoke)).Invoke();
            AwaitRepublished(properties, title);
        });

        Assert.True(offUnder.Count == 0, $"Save, kept after a conflict, went off with the keys on {string.Join(", ", offUnder)}");
        Assert.Equal(1, conflicts);
        var now = Assert.IsType<TextBox>(Keyboard.FocusedElement);
        Assert.Equal("title", Assert.IsType<PropertyRowViewModel>(now.DataContext).KeyIdentity);
        Assert.Equal("Hello there", now.Text);
    });

    /// <summary>Plan 47 CB-17b (#1866, CD11): only Save's own press moves the keys ahead of
    /// its write. Enter in the property's field commits with the keys left on the field (the
    /// republish then lands them on its fresh field, as before); a confirmed Delete leaves them
    /// on Delete, whose row goes away with the write.</summary>
    [Fact]
    public void EnterInTheFieldAndADeleteMoveTheKeysNowhereAtThePress() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        NotePropertiesViewModel properties = OpenProperties(host);
        PropertyRowViewModel title = Row(properties, "title");
        TextBox editor = RowControl<TextBox>(host, title);
        Assert.True(editor.Focus(), "premise: the title's editor refused the keys");
        editor.Text = "Hello there";
        host.Settle();
        List<IInputElement> changes = host.RecordFocusChanges();

        foreach (RoutedEvent direction in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
        {
            InputManager.Current.ProcessInput(
                new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(host.Shell)!, Environment.TickCount, Key.Enter)
                {
                    RoutedEvent = direction,
                });
        }

        Assert.True(title.WriteInFlight, "premise: Enter in the field started no write");
        Assert.True(changes.Count == 0, $"Enter in the field moved the keys at its press: {string.Join(" -> ", changes)}");
        Assert.Same(editor, Keyboard.FocusedElement);
        AwaitRepublished(properties, title);

        PropertyRowViewModel done = Row(properties, "done");
        host.Workspace.PropertyDeleteConfirmation = (_, _) => true;
        ButtonBase delete = DeleteOf(host, done);
        Assert.True(delete.IsEnabled && delete.Focus(), "premise: the clean row's Delete refused the keys");
        changes.Clear();

        Click(delete);

        Assert.True(done.WriteInFlight, "premise: the confirmed Delete started no write");
        Assert.True(changes.Count == 0, $"Delete moved the keys at its press: {string.Join(" -> ", changes)}");
        Assert.Same(delete, Keyboard.FocusedElement);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !properties.IsLoading && properties.Rows.All(row => row.KeyIdentity != "done"), TimeSpan.FromSeconds(30)),
            "the delete never republished the rows");
        PumpedDispatcher.Drain();
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), the lead's ruling): Save stays on from its press until
    /// the republish replaces its row. Its write's in-flight mark turned it off at the press, the
    /// clean draft the write landed kept it off, and NVDA said "unavailable". The keys still go to
    /// the property's field at the press. The stays-on witness of Save's style default
    /// (PropertyRowTemplate's CommitCommand, off unless IsDirty). Save by Enter. Its write is held
    /// before the session call, then the republish's read is held, so the act ends with the write
    /// landed (WriteInFlight false, the draft clean) and the row not yet replaced.</summary>
    [Fact]
    public void SaveStaysOnFromItsPressUntilTheRepublish() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        NotePropertiesViewModel properties = OpenProperties(host);
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        PropertyRowViewModel title = Row(properties, "title");
        TextBox field = RowControl<TextBox>(host, title);
        field.Text = "Hello there";
        host.Settle();
        var save = (Button)ShownShell.Descendants(host.Shell).OfType<ButtonBase>()
            .Single(button => button.IsVisible && ReferenceEquals(button.DataContext, title) && ReferenceEquals(button.Command, title.CommitCommand));
        Assert.True(IsAPartOf(save, save.FindResource("PropertyRowTemplate")), "premise: this Save is not the row template's Save");
        Assert.True(save.IsEnabled && save.Focus(), "premise: the title's Save refused the keys");
        using var write = new HeldWork(hook => tab.PropertyWriteHookForTests = hook);
        using var read = new HeldWork(hook => properties.RefreshReadHookForTests = hook);

        KeysFirstRecorder.AssertItStaysOn("Save", save, () =>
        {
            Press(Key.Enter);
            Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "Save's write never reached its hold");
            Assert.True(ReferenceEquals(field, Keyboard.FocusedElement), $"the keys did not go to the field at Save's press, but to {Keyboard.FocusedElement}");
            write.Release();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => read.Entered && !title.WriteInFlight, TimeSpan.FromSeconds(30)),
                "the write never landed and started the republish's read");
            host.Settle();
        }, () => read.Entered && !title.WriteInFlight && !title.IsDirty);

        Assert.True(ReferenceEquals(field, Keyboard.FocusedElement), $"the keys left the field before the republish, for {Keyboard.FocusedElement}");
        read.Release();
        AwaitRepublished(properties, title);
        write.AssertHeldUntilReleased();
        read.AssertHeldUntilReleased();
        var now = Assert.IsType<TextBox>(Keyboard.FocusedElement);
        var fresh = Assert.IsType<PropertyRowViewModel>(now.DataContext);
        Assert.Equal("title", fresh.KeyIdentity);
        Assert.Equal("Hello there", now.Text);
        Assert.False(SaveOf(host, fresh).IsEnabled, "the republished row's Save came on with its draft clean");
        Assert.Contains("title: Hello there", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>Plan 47 CB-46 (#2040 (a)): a press on Save while its write is in flight writes
    /// nothing and says the existing refusal once, "Wait for the current save to finish.". The
    /// held write then lands once. The keys are put back on Save after its first press sent them
    /// to the field, and both presses are Enter.</summary>
    [Fact]
    public void APressOnSaveWhileItsWriteIsInFlightSaysWaitOnceAndWritesNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, TextBox field, Button save) = TitleChangedOnSave(host);
        var writes = new StrongBox<int>();
        using HeldWork write = HoldTheWrites(tab, writes);
        Press(Key.Enter);
        Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "premise: Save's write never reached its hold");
        host.Settle();
        Assert.True(ReferenceEquals(field, Keyboard.FocusedElement), $"premise: the keys did not go to the field at Save's press, but to {Keyboard.FocusedElement}");
        Assert.True(
            save.IsEnabled && save.Focus() && ReferenceEquals(save, Keyboard.FocusedElement),
            $"Save is off while its write is in flight, so no press reaches it (on: {save.IsEnabled}; the keys are on {Keyboard.FocusedElement})");
        int heard = host.Announced.Count;

        Press(Key.Enter);
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        write.Release();
        AwaitRepublished(properties, title);
        write.AssertHeldUntilReleased();

        Assert.True(Refusals(said) == 1, $"a press on Save while its write was in flight said '{WaitForTheSave}' {Refusals(said)} times: {string.Join(" | ", said)}");
        Assert.DoesNotContain(said, line => line is A11yEvent.PropertyChanged or A11yEvent.PropertyEditConflict);
        Assert.Equal(1, Volatile.Read(ref writes.Value));
        _ = Assert.Single(host.Announced.Skip(heard).OfType<A11yEvent.PropertyChanged>());
        Assert.Contains("title: Hello there", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>Plan 47 CB-46 (#2040 (a)): once the write has landed and before the republish
    /// replaces the row, the row still carries the hash it was read at. A press there, on Save or
    /// in the field, asked the conflict question of that old hash. It says the refusal once, as
    /// while the write is in flight, writes nothing and asks nothing: the two times are one to the
    /// reader. Once the republish has replaced the row, Enter in the new field writes with no
    /// refusal.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APressAfterTheWriteLandsBeforeTheRepublishSaysWaitAndAsksNothing(bool onSave) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, TextBox field, Button save) = TitleChangedOnSave(host);
        int conflicts = 0;
        host.Workspace.PropertyConflictDialog = (_, _, _, _) => conflicts++;
        StrongBox<int> writes = CountTheWrites(tab);
        using var read = new HeldWork(hook => properties.RefreshReadHookForTests = hook);
        Press(Key.Enter);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => read.Entered && !title.WriteInFlight, TimeSpan.FromSeconds(30)),
            "premise: the write never landed and started the republish's read");
        host.Settle();
        UIElement pressed = onSave ? save : field;
        Assert.True(
            pressed.IsEnabled && pressed.Focus() && ReferenceEquals(pressed, Keyboard.FocusedElement),
            $"{(onSave ? "Save" : "the field")} cannot take the keys once the write has landed (on: {pressed.IsEnabled}; the keys are on {Keyboard.FocusedElement})");
        int heard = host.Announced.Count;

        Press(Key.Enter);
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        read.Release();
        AwaitRepublished(properties, title);
        read.AssertHeldUntilReleased();

        Assert.True(
            Refusals(said) == 1,
            $"a press {(onSave ? "on Save" : "in the field")} after the write landed said '{WaitForTheSave}' {Refusals(said)} times: {string.Join(" | ", said)}");
        Assert.DoesNotContain(said, line => line is A11yEvent.PropertyEditConflict);
        Assert.Equal(0, conflicts);
        Assert.Equal(1, Volatile.Read(ref writes.Value));

        PropertyRowViewModel fresh = Row(properties, "title");
        Assert.True(RowControl<TextBox>(host, fresh).Focus(), "premise: the republished field refused the keys");
        heard = host.Announced.Count;
        Press(Key.Enter);
        AwaitRepublished(properties, fresh);
        Assert.Equal(0, Refusals(host.Announced.Skip(heard)));
        Assert.Equal(2, Volatile.Read(ref writes.Value));
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), ruling 5): the republish's read fails after the write
    /// landed. Save stayed on until then, so the keys can rest on it, and it never goes off with
    /// them on it: the failed read takes every row away (PublishProperties) and the keys land on
    /// the header's Add property. The read's failure is said, and no refusal and no
    /// conflict.</summary>
    [Fact]
    public void AFailedRepublishTakesTheRowAwayWithoutTurningItsSaveOffUnderTheKeys() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        (NotePropertiesViewModel properties, _, PropertyRowViewModel title, _, Button save) = TitleChangedOnSave(host);
        using var read = new HeldWork(hook => properties.RefreshReadHookForTests = hook is null ? null : () =>
        {
            hook?.Invoke();
            throw new System.IO.IOException("the republish's read failed");
        });
        Press(Key.Enter);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => read.Entered && !title.WriteInFlight, TimeSpan.FromSeconds(30)),
            "premise: the write never landed and started the republish's read");
        host.Settle();
        Assert.True(
            save.IsEnabled && save.Focus() && ReferenceEquals(save, Keyboard.FocusedElement),
            $"Save went off once its write landed, before the republish, so the keys cannot rest on it (on: {save.IsEnabled}; the keys are on {Keyboard.FocusedElement})");
        int heard = host.Announced.Count;

        List<string> offUnder = KeysFirstRecorder.DisabledWithTheKeysInside(save, () =>
        {
            read.Release();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !properties.IsLoading && properties.LoadError is not null, TimeSpan.FromSeconds(30)),
                "the failed read never published");
            PumpedDispatcher.Drain();
        });
        read.AssertHeldUntilReleased();

        Assert.True(offUnder.Count == 0, $"Save went off with the keys on {string.Join(", ", offUnder)}");
        Assert.Empty(properties.Rows);
        var now = Assert.IsAssignableFrom<FrameworkElement>(Keyboard.FocusedElement);
        Assert.Equal("PropertiesAddButton", System.Windows.Automation.AutomationProperties.GetAutomationId(now));
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        _ = Assert.Single(said.OfType<A11yEvent.PropertiesReloadFailed>());
        Assert.Equal(0, Refusals(said));
        Assert.DoesNotContain(said, line => line is A11yEvent.PropertyEditConflict);
        Assert.Contains("title: Hello there", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), ruling 4): Save stays on through a write that fails, and
    /// after it the draft is still unsaved and Save is on, as before. The write fails at the tab's
    /// write seam, before the session call, so the note is unchanged and nothing republishes. A
    /// second press then writes, with no refusal.</summary>
    [Fact]
    public void SaveStaysOnThroughAWriteThatFails() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, _, Button save) = TitleChangedOnSave(host);
        int calls = 0;
        using var write = new HeldWork(hook => tab.PropertyWriteHookForTests = () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                hook?.Invoke();
                throw new System.IO.IOException("the write failed");
            }
        });

        KeysFirstRecorder.AssertItStaysOn("Save, its write failing", save, () =>
        {
            Press(Key.Enter);
            Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "Save's write never reached its hold");
            write.Release();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !title.WriteInFlight && host.Announced.OfType<A11yEvent.PropertyEditFailed>().Any(), TimeSpan.FromSeconds(30)),
                "the failed write never ended");
            host.Settle();
        }, () => !title.WriteInFlight && host.Announced.OfType<A11yEvent.PropertyEditFailed>().Any());

        write.AssertHeldUntilReleased();
        Assert.True(title.IsDirty, "the failed write left the draft clean");
        Assert.True(save.IsEnabled && save.Focus(), "Save is not on, with the keys, after its write failed with the draft unsaved");
        int heard = host.Announced.Count;
        Press(Key.Enter);
        AwaitRepublished(properties, title);
        Assert.Equal(0, Refusals(host.Announced.Skip(heard)));
        Assert.Equal(2, Volatile.Read(ref calls));
        Assert.Contains("title: Hello there", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>Plan 47 CB-46 (#2040 (a); one physical press, one step): Enter held on Save saves
    /// once. Its press sends the keys to the field, where the repeats arrive: the keyboard's own
    /// (the previous-key-state bit set), or, under NVDA, which leaves Enter on a button to the
    /// keyboard and takes a hold over in a text, a key-up with no press there and then a key-down
    /// and key-up pair per repeat (TimedKeys, after RecordedHolds.FilesRow). Each repeat pressed
    /// again and said the wait. Now none says anything.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEnterHeldOnSaveSavesOnceAndSaysNothingMore(bool underNvda) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, TextBox field, _) = TitleChangedOnSave(host);
        var writes = new StrongBox<int>();
        using HeldWork write = HoldTheWrites(tab, writes);
        using var keys = new TimedKeys(host.Shell);
        int heard = host.Announced.Count;

        keys.Down(0);
        Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "premise: Enter on Save started no write");
        Assert.True(ReferenceEquals(field, Keyboard.FocusedElement), $"premise: the keys did not go to the field at Save's press, but to {Keyboard.FocusedElement}");
        if (underNvda)
        {
            keys.PairsAfterARawPress(515, 6);
        }
        else
        {
            keys.RawRepeats(500, 6);
            keys.Up(700);
        }

        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        write.Release();
        AwaitRepublished(properties, title);
        write.AssertHeldUntilReleased();

        Assert.True(
            Refusals(said) == 0,
            $"Enter held on Save said '{WaitForTheSave}' {Refusals(said)} times{(underNvda ? " under NVDA" : "")}: {string.Join(" | ", said)}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));
        Assert.Contains("title: Hello there", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>Plan 47 CB-46 (#2040 (a); one physical press, one step): Enter held in the
    /// property's field saves once. The keyboard's own repeats, or NVDA's pairs, arrive in the
    /// field while the write is in flight, and in the republished row's field after it. With a
    /// quick write NVDA's all arrive in the republished field, the first where a hold's first
    /// repeat falls. Each pressed again: the wait while the row was saving, and a second write
    /// after the republish. Now none does anything. NVDA's pairs in the same field as the press
    /// read as new presses (HeldEnterRule), so while the row is saving their pace tells
    /// (HeldKey.CameAtAHoldsPace; Codex round 1).</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void AnEnterHeldInTheFieldSavesOnceAndSaysNothingMore(bool underNvda, bool whileSaving) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, TextBox field, _) = TitleChangedOnSave(host);
        Assert.True(field.Focus() && ReferenceEquals(field, Keyboard.FocusedElement), "premise: the title's field refused the keys");
        var writes = new StrongBox<int>();
        using HeldWork write = HoldTheWrites(tab, writes);
        using var keys = new TimedKeys(host.Shell);
        int heard = host.Announced.Count;

        if (underNvda)
        {
            keys.Pair(0);
        }
        else
        {
            keys.Down(0);
        }

        Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "premise: Enter in the field started no write");
        if (underNvda && whileSaving)
        {
            keys.Pairs(516, 3);
        }
        else if (whileSaving)
        {
            keys.RawRepeats(500, 3);
        }

        write.Release();
        AwaitRepublished(properties, title);
        var republished = Assert.IsType<TextBox>(Keyboard.FocusedElement);
        Assert.NotSame(field, republished);
        if (underNvda)
        {
            keys.Pairs(whileSaving ? 657 : 516, 6);
        }
        else
        {
            keys.RawRepeats(599, 3);
            keys.Up(700);
        }

        host.Settle();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !properties.IsLoading && properties.Rows.All(row => !row.WriteInFlight), TimeSpan.FromSeconds(30)),
            "a write the held Enter started never ended");
        write.AssertHeldUntilReleased();
        A11yEvent[] said = [.. host.Announced.Skip(heard)];

        Assert.True(
            Refusals(said) == 0,
            $"Enter held in the field said '{WaitForTheSave}' {Refusals(said)} times{(underNvda ? " under NVDA" : "")}: {string.Join(" | ", said)}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));
        _ = Assert.Single(said.OfType<A11yEvent.PropertyChanged>());
    });

    /// <summary>Plan 47 CB-46 (#2040 (a); one physical press, one step): a key held on Save, or
    /// Enter held in the field, while the row is saving says the refusal once. A WPF button clicks
    /// on every Enter key-down, so an Enter's repeats must press nothing (HeldKey); Space clicks
    /// once, at its key-up. The keyboard's own repeats: NVDA leaves Enter on a button to the
    /// keyboard, and what it sends in a field is in
    /// <see cref="EachPressInAFieldWhileTheNotesWriteIsTakenSaysWaitOnce"/>.</summary>
    [Theory]
    [InlineData(Key.Enter, true)]
    [InlineData(Key.Space, true)]
    [InlineData(Key.Enter, false)]
    public void AKeyHeldWhileItsRowIsSavingSaysWaitOnce(Key key, bool onSave) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, TextBox field, Button save) = TitleChangedOnSave(host);
        var writes = new StrongBox<int>();
        using HeldWork write = HoldTheWrites(tab, writes);
        using var keys = new TimedKeys(host.Shell);
        keys.Down(0);
        keys.Up(80);
        Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "premise: Enter on Save started no write");
        host.Settle();
        UIElement held = onSave ? save : field;
        Assert.True(
            held.IsEnabled && held.Focus() && ReferenceEquals(held, Keyboard.FocusedElement),
            $"{(onSave ? "Save" : "the field")} cannot take the keys while the row is saving (on: {held.IsEnabled}; the keys are on {Keyboard.FocusedElement})");
        int heard = host.Announced.Count;

        keys.Down(2000, key);
        for (int repeat = 0; repeat < 6; repeat++)
        {
            keys.Down(2500 + (33 * repeat), key, raw: true);
        }

        keys.Up(2700, key);
        host.Settle();
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        IInputElement? after = Keyboard.FocusedElement;
        write.Release();
        AwaitRepublished(properties, title);
        write.AssertHeldUntilReleased();

        Assert.True(
            Refusals(said) == 1,
            $"{key} held {(onSave ? "on Save" : "in the field")} for six repeats while the row was saving said '{WaitForTheSave}' {Refusals(said)} times, not once");
        Assert.True(ReferenceEquals(held, after), $"the held {key} sent the keys from {held} to {after}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64; Codex round 1): while the title is saving, Enter
    /// in its field, or in another property's field of the note, says the refusal once for each
    /// press. Under NVDA a press and each repeat of it come as a key-down and a key-up in one step
    /// (P), all in the one field, and only their pace tells them apart. In turn: a press held for three repeats, two presses 700 ms apart, a hold
    /// and then a press as long after it as a first repeat would come, and a finger's two quick
    /// presses, each let go (D and U). The keyboard's own repeats are in
    /// <see cref="AKeyHeldWhileItsRowIsSavingSaysWaitOnce"/>.</summary>
    [Theory]
    [InlineData("title", "P2000 P2516 P2563 P2610", 1)]
    [InlineData("title", "P2000 P2700", 2)]
    [InlineData("title", "P2000 P2516 P2563 P2610 P3110", 2)]
    [InlineData("title", "D2000 U2060 D2090 U2150", 2)]
    [InlineData("author", "P2000 P2516 P2563 P2610", 1)]
    [InlineData("author", "P2000 P2700", 2)]
    public void EachPressInAFieldWhileTheNotesWriteIsTakenSaysWaitOnce(string property, string sent, int presses) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", TwoTexts));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, _, _) = TitleChangedOnSave(host);
        var writes = new StrongBox<int>();
        using HeldWork write = HoldTheWrites(tab, writes);
        using var keys = new TimedKeys(host.Shell);
        keys.Down(0);
        keys.Up(80);
        Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "premise: Enter on Save started no write");
        host.Settle();
        TextBox field = RowControl<TextBox>(host, Row(properties, property));
        Assert.True(field.Focus() && ReferenceEquals(field, Keyboard.FocusedElement), $"premise: the {property}'s field refused the keys while the title is saving");
        int heard = host.Announced.Count;

        foreach (string step in sent.Split(' '))
        {
            int at = int.Parse(step[1..], System.Globalization.CultureInfo.InvariantCulture);
            switch (step[0])
            {
                case 'P':
                    keys.Pair(at);
                    break;
                case 'D':
                    keys.Down(at);
                    break;
                default:
                    keys.Up(at);
                    break;
            }
        }

        host.Settle();
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        write.Release();
        AwaitRepublished(properties, title);
        write.AssertHeldUntilReleased();

        Assert.True(
            Refusals(said) == presses,
            $"{sent} in the {property}'s field while the title was saving said '{WaitForTheSave}' {Refusals(said)} times, not {presses}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64): the title's write takes the note's, and Enter
    /// in another property's field says the wait, pressed once or held under NVDA. Once the write
    /// has landed and the rows are republished, the first Enter there saves that property, and
    /// says no wait (green on both).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnotherPropertysEnterSavesOnceTheNotesWriteHasLanded(bool heldBefore) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", TwoTexts));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, _, _) = TitleChangedOnSave(host);
        TextBox field = RowControl<TextBox>(host, Row(properties, "author"));
        field.Text = "Ann Lee";
        var writes = new StrongBox<int>();
        using HeldWork write = HoldTheWrites(tab, writes);
        using var keys = new TimedKeys(host.Shell);
        keys.Down(0);
        keys.Up(80);
        Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "premise: Enter on Save started no write");
        host.Settle();
        Assert.True(field.Focus() && ReferenceEquals(field, Keyboard.FocusedElement), "premise: the author's field refused the keys while the title is saving");
        keys.Pair(2000);
        if (heldBefore)
        {
            keys.Pairs(2516, 3);
        }

        write.Release();
        AwaitRepublished(properties, title);
        write.AssertHeldUntilReleased();
        PropertyRowViewModel author = Row(properties, "author");
        Assert.True(
            Keyboard.FocusedElement is TextBox { Text: "Ann Lee" } now && ReferenceEquals(now.DataContext, author),
            $"premise: the keys are not in the republished author's field with its draft, but on {Keyboard.FocusedElement}");
        int heard = host.Announced.Count;

        keys.Pair(3310);
        AwaitRepublished(properties, author);

        Assert.Equal(0, Refusals(host.Announced.Skip(heard)));
        Assert.Equal(2, Volatile.Read(ref writes.Value));
        Assert.Contains("author: Ann Lee", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64): the title's write has landed and the rows are
    /// not yet republished, so another property's row still has the hash from before it. A press
    /// there asked the conflict question of that hash, and Delete asked its confirmation first.
    /// In its field, on its Save and on its Delete, a held Enter says the wait once and asks
    /// nothing. Once the rows are republished the next Enter there saves, or asks to delete and
    /// deletes, and says no wait.</summary>
    [Theory]
    [InlineData("field")]
    [InlineData("Save")]
    [InlineData("Delete")]
    public void APressOnAnotherPropertyBeforeTheRepublishSaysWaitOnceAndAsksNothing(string on) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", TwoTexts));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, _, _) = TitleChangedOnSave(host);
        if (on != "Delete")
        {
            // Delete is off while the draft is unsaved, and Save is off while it is not.
            RowControl<TextBox>(host, Row(properties, "author")).Text = "Ann Lee";
        }

        (List<string> asked, StrongBox<int> conflicts) = CountTheQuestions(host);
        StrongBox<int> writes = CountTheWrites(tab);
        using var read = new HeldWork(hook => properties.RefreshReadHookForTests = hook);
        Press(Key.Enter);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => read.Entered && !title.WriteInFlight, TimeSpan.FromSeconds(30)),
            "premise: the write never landed and started the republish's read");
        host.Settle();
        TakeTheKeysToTheAuthor();
        using var keys = new TimedKeys(host.Shell);
        int heard = host.Announced.Count;

        if (on == "field")
        {
            keys.Pair(2000);
            keys.Pairs(2516, 3);
        }
        else
        {
            keys.Down(2000);
            keys.RawRepeats(2500, 3);
            keys.Up(2600);
        }

        host.Settle();
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        Assert.True(asked.Count == 0, $"Enter on the author's {on} asked the delete confirmation ({string.Join(" | ", asked)})");
        Assert.True(conflicts.Value == 0, $"Enter on the author's {on} asked the conflict question {conflicts.Value} times");
        Assert.DoesNotContain(said, line => line is A11yEvent.PropertyEditConflict);
        Assert.True(
            Refusals(said) == 1,
            $"Enter held on the author's {on} before the republish said '{WaitForTheSave}' {Refusals(said)} times: {string.Join(" | ", said)}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));

        read.Release();
        AwaitRepublished(properties, title);
        read.AssertHeldUntilReleased();
        PropertyRowViewModel republished = TakeTheKeysToTheAuthor();
        heard = host.Announced.Count;
        keys.Down(5000);
        keys.Up(5080);
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => !properties.IsLoading && !properties.Rows.Contains(republished),
                TimeSpan.FromSeconds(30)),
            $"Enter on the republished author's {on} wrote nothing");
        host.Settle();

        Assert.Equal(0, Refusals(host.Announced.Skip(heard)));
        Assert.Equal(on == "Delete" ? 1 : 0, asked.Count);
        Assert.Equal(0, conflicts.Value);
        Assert.Equal(2, Volatile.Read(ref writes.Value));
        string onDisk = host.Read("a.md");
        Assert.Contains("title: Hello there", onDisk, StringComparison.Ordinal);
        Assert.Equal(on == "Delete" ? 0 : 1, onDisk.Split('\n').Count(line => line == "author: Ann Lee"));
        Assert.DoesNotContain("author: Ann\n", onDisk, StringComparison.Ordinal);

        PropertyRowViewModel TakeTheKeysToTheAuthor()
        {
            PropertyRowViewModel author = Row(properties, "author");
            UIElement control = on switch
            {
                "field" => RowControl<TextBox>(host, author),
                "Save" => SaveOf(host, author),
                _ => DeleteOf(host, author),
            };
            Assert.True(
                control.IsEnabled && control.Focus() && ReferenceEquals(control, Keyboard.FocusedElement),
                $"premise: the author's {on} cannot take the keys (on: {control.IsEnabled}; they are on {Keyboard.FocusedElement})");
            return author;
        }
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64): while the title's write is in flight, a press on
    /// another property's Delete asked the delete confirmation and then said the wait. Held, it
    /// says the wait once and asks nothing.</summary>
    [Fact]
    public void AnotherPropertysDeleteWhileTheNotesWriteIsInFlightSaysWaitOnceAndAsksNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", TwoTexts));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, _, _) = TitleChangedOnSave(host);
        (List<string> asked, StrongBox<int> conflicts) = CountTheQuestions(host);
        var writes = new StrongBox<int>();
        using HeldWork write = HoldTheWrites(tab, writes);
        using var keys = new TimedKeys(host.Shell);
        keys.Down(0);
        keys.Up(80);
        Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "premise: Enter on Save started no write");
        host.Settle();
        ButtonBase delete = DeleteOf(host, Row(properties, "author"));
        Assert.True(
            delete.IsEnabled && delete.Focus() && ReferenceEquals(delete, Keyboard.FocusedElement),
            $"premise: the author's Delete cannot take the keys (on: {delete.IsEnabled}; they are on {Keyboard.FocusedElement})");
        int heard = host.Announced.Count;

        keys.Down(2000);
        keys.RawRepeats(2500, 3);
        keys.Up(2600);
        host.Settle();
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        write.Release();
        AwaitRepublished(properties, title);
        write.AssertHeldUntilReleased();

        Assert.True(asked.Count == 0, $"Enter on the author's Delete asked the delete confirmation ({string.Join(" | ", asked)})");
        Assert.Equal(0, conflicts.Value);
        Assert.True(
            Refusals(said) == 1,
            $"Enter held on the author's Delete said '{WaitForTheSave}' {Refusals(said)} times: {string.Join(" | ", said)}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));
        Assert.Contains("author: Ann\n", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64): the Add property sheet opened after a write has
    /// landed and before the republish has the hash from before it. Enter in it, held under NVDA,
    /// asked the conflict question. It says the wait once and asks nothing. A sheet opened once
    /// the rows are republished adds.</summary>
    [Fact]
    public void AnAddBeforeTheRepublishSaysWaitOnceAndAsksNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, _, _) = TitleChangedOnSave(host);
        (_, StrongBox<int> conflicts) = CountTheQuestions(host);
        StrongBox<int> writes = CountTheWrites(tab);
        using var read = new HeldWork(hook => properties.RefreshReadHookForTests = hook);
        Press(Key.Enter);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => read.Entered && !title.WriteInFlight, TimeSpan.FromSeconds(30)),
            "premise: the write never landed and started the republish's read");
        OpenTheAddSheetOn(host, "status");
        using var keys = new TimedKeys(host.Shell);
        int heard = host.Announced.Count;

        keys.Pair(2000);
        keys.Pairs(2516, 3);
        host.Settle();
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        read.Release();
        AwaitRepublished(properties, title);
        read.AssertHeldUntilReleased();

        Assert.True(conflicts.Value == 0, $"Enter in the sheet asked the conflict question {conflicts.Value} times");
        Assert.DoesNotContain(said, line => line is A11yEvent.PropertyEditConflict);
        Assert.True(
            Refusals(said) == 1,
            $"Enter held in the sheet said '{WaitForTheSave}' {Refusals(said)} times: {string.Join(" | ", said)}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));

        host.Workspace.CloseAddPropertySheetCommand.Execute(null);
        host.Settle();
        OpenTheAddSheetOn(host, "status");
        heard = host.Announced.Count;
        keys.Pair(5000);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Workspace.AddPropertySheet is null && !properties.IsLoading, TimeSpan.FromSeconds(30)),
            "Enter in a sheet opened after the republish added nothing");
        Assert.Equal(0, Refusals(host.Announced.Skip(heard)));
        Assert.Equal(2, Volatile.Read(ref writes.Value));
        Assert.Contains("status:", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64): an add makes no row save, and once it has landed
    /// the rows have the hash from before it all the same. Enter in a property's field before the
    /// republish says the wait once and asks no conflict question.</summary>
    [Fact]
    public void APressInAFieldAfterAnAddLandsSaysWaitOnceAndAsksNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", TwoTexts));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        NotePropertiesViewModel properties = OpenProperties(host);
        (_, StrongBox<int> conflicts) = CountTheQuestions(host);
        StrongBox<int> writes = CountTheWrites(host.Workspace.ActiveGroup.ActiveTab!);
        using var read = new HeldWork(hook => properties.RefreshReadHookForTests = hook);
        OpenTheAddSheetOn(host, "status");
        using var keys = new TimedKeys(host.Shell);
        keys.Pair(0);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => read.Entered && host.Workspace.AddPropertySheet is null, TimeSpan.FromSeconds(30)),
            "premise: the add never landed and started the republish's read");
        host.Settle();
        TextBox field = RowControl<TextBox>(host, Row(properties, "author"));
        Assert.True(field.Focus() && ReferenceEquals(field, Keyboard.FocusedElement), "premise: the author's field refused the keys");
        int heard = host.Announced.Count;

        keys.Pair(2000);
        keys.Pairs(2516, 3);
        host.Settle();
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        read.Release();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !properties.IsLoading && properties.Rows.Count == 5, TimeSpan.FromSeconds(30)),
            "the add's republish never came");
        read.AssertHeldUntilReleased();

        Assert.True(conflicts.Value == 0, $"Enter in the author's field asked the conflict question {conflicts.Value} times");
        Assert.True(
            Refusals(said) == 1,
            $"Enter held in the author's field said '{WaitForTheSave}' {Refusals(said)} times: {string.Join(" | ", said)}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64): the wait does not outlive the republish that
    /// never comes. Its read fails, and the rows a later refresh brings are not refused; or the
    /// note is closed before it and opened again, and neither are the new header's (green on
    /// both).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARepublishThatNeverComesLeavesNoWaitBehind(bool itsReadFails) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", TwoTexts));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, _, PropertyRowViewModel title, _, _) = TitleChangedOnSave(host);
        (_, StrongBox<int> conflicts) = CountTheQuestions(host);
        NotePropertiesViewModel first = properties;
        using var read = new HeldWork(hook => first.RefreshReadHookForTests = hook is null ? null : () =>
        {
            hook.Invoke();
            if (itsReadFails)
            {
                throw new System.IO.IOException("the republish's read failed");
            }
        });
        Press(Key.Enter);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => read.Entered && !title.WriteInFlight, TimeSpan.FromSeconds(30)),
            "premise: the write never landed and started the republish's read");
        host.Settle();

        if (itsReadFails)
        {
            read.Release();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !first.IsLoading && first.LoadError is not null, TimeSpan.FromSeconds(30)),
                "premise: the failed read never published");
            first.RefreshProperties();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => !first.IsLoading && first.Rows.Count == 4, TimeSpan.FromSeconds(30)),
                "premise: the later refresh brought no rows");
            host.Settle();
        }
        else
        {
            host.Workspace.CloseActiveTabCommand.Execute(null);
            host.Settle();
            properties = OpenProperties(host);
            Assert.NotSame(first, properties);
        }

        PropertyRowViewModel author = Row(properties, "author");
        TextBox field = RowControl<TextBox>(host, author);
        field.Text = "Ann Lee";
        Assert.True(field.Focus() && ReferenceEquals(field, Keyboard.FocusedElement), "premise: the author's field refused the keys");
        int heard = host.Announced.Count;
        Press(Key.Enter);
        AwaitRepublished(properties, author);
        read.Release();
        read.AssertHeldUntilReleased();

        Assert.Equal(0, Refusals(host.Announced.Skip(heard)));
        Assert.Equal(0, conflicts.Value);
        string onDisk = host.Read("a.md");
        Assert.Contains("title: Hello there", onDisk, StringComparison.Ordinal);
        Assert.Contains("author: Ann Lee", onDisk, StringComparison.Ordinal);
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64): the Add property sheet writes to the same note,
    /// so while a write of the note is taken Enter in it says the same wait. Held, it says it once
    /// for its press, or not at all when the press was the one that added. By the keyboard's own
    /// repeats and by NVDA's pairs.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AnEnterHeldInTheAddPropertySheetSaysWaitOncePerPress(bool underNvda, bool itAdds) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, _, _) = TitleChangedOnSave(host);
        var writes = new StrongBox<int>();
        using HeldWork write = HoldTheWrites(tab, writes);
        using var keys = new TimedKeys(host.Shell);
        if (!itAdds)
        {
            keys.Down(0);
            keys.Up(80);
            Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "premise: Enter on Save started no write");
        }

        host.Workspace.OpenAddPropertySheet();
        TextBox key = host.Shell.AddPropertyKeyTextBox;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => key.IsKeyboardFocused, TimeSpan.FromSeconds(10)),
            $"premise: the sheet did not take the keys (they are on {Keyboard.FocusedElement})");
        key.Text = "status";
        host.Settle();
        int heard = host.Announced.Count;

        keys.Down(2000);
        if (underNvda)
        {
            keys.Up(2000);
        }

        Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "premise: Enter in the sheet started no write");
        if (underNvda)
        {
            keys.Pairs(2516, 3);
        }
        else
        {
            keys.RawRepeats(2500, 3);
            keys.Up(2600);
        }

        host.Settle();
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        write.Release();
        if (itAdds)
        {
            Assert.True(
                PumpedDispatcher.PumpUntil(() => host.Workspace.AddPropertySheet is null && !properties.IsLoading, TimeSpan.FromSeconds(30)),
                "the add never landed");
        }
        else
        {
            AwaitRepublished(properties, title);
            host.Workspace.CloseAddPropertySheetCommand.Execute(null);
        }

        host.Settle();
        write.AssertHeldUntilReleased();

        int presses = itAdds ? 0 : 1;
        Assert.True(
            Refusals(said) == presses,
            $"Enter held in the Add property sheet said '{WaitForTheSave}' {Refusals(said)} times, not {presses}: {string.Join(" | ", said)}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));
        Assert.Equal(itAdds, host.Read("a.md").Contains("status:", StringComparison.Ordinal));
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64): while no write of the note is taken, an Enter at a
    /// hold's pace is judged as before: NVDA's pairs in the field of their press are presses, and
    /// each acts. With the note itself unsaved each says to save it first, so none starts a write
    /// (green on both).</summary>
    [Fact]
    public void ARowThatIsNotSavingTakesNvdasRepeatsAsItDid() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (_, WorkspaceTabViewModel tab, PropertyRowViewModel title, TextBox field, _) = TitleChangedOnSave(host);
        tab.Text += "\nAn unsaved line.\n";
        host.Settle();
        Assert.True(tab.IsDirty, "premise: the edit left the tab clean");
        Assert.True(field.Focus() && ReferenceEquals(field, Keyboard.FocusedElement), "premise: the title's field refused the keys");
        StrongBox<int> writes = CountTheWrites(tab);
        using var keys = new TimedKeys(host.Shell);
        int heard = host.Announced.Count;

        keys.Pair(0);
        keys.Pairs(516, 3);
        host.Settle();

        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        int saveFirst = said.Count(line => line is A11yEvent.HostComposed composed
            && composed.Text.StartsWith("Save the note before editing properties.", StringComparison.Ordinal));
        Assert.True(saveFirst == 4, $"a press and NVDA's three repeats said to save the note {saveFirst} times, not 4: {string.Join(" | ", said)}");
        Assert.False(title.Saving, "the row was saving");
        Assert.Equal(0, Volatile.Read(ref writes.Value));
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64): once the write has landed, the row's draft is
    /// clean and its Delete is on, and until the republish replaces the row it still carries the
    /// hash it was read at. A press on that Delete asked the delete confirmation and then the
    /// conflict question of the old hash. It says the refusal once, as Save does, asks nothing,
    /// writes and deletes nothing, and the keys stay on Delete. By Enter and Space through the
    /// window's keyboard (TimedKeys), and by UI Automation's Invoke. Once the republish has
    /// replaced the row, the new row's Delete deletes as before: the guard.</summary>
    [Theory]
    [InlineData("Enter")]
    [InlineData("Space")]
    [InlineData("Invoke")]
    public void APressOnDeleteAfterTheWriteLandsBeforeTheRepublishSaysWaitOnceAndAsksNothing(string how) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, _, _) = TitleChangedOnSave(host);
        var asked = new List<string>();
        host.Workspace.PropertyDeleteConfirmation = (heading, _) =>
        {
            asked.Add(heading);
            return true;
        };
        int conflicts = 0;
        host.Workspace.PropertyConflictDialog = (_, _, _, _) => conflicts++;
        StrongBox<int> writes = CountTheWrites(tab);
        using var read = new HeldWork(hook => properties.RefreshReadHookForTests = hook);
        Press(Key.Enter);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => read.Entered && !title.WriteInFlight, TimeSpan.FromSeconds(30)),
            "premise: the write never landed and started the republish's read");
        host.Settle();
        ButtonBase delete = DeleteOf(host, title);
        Assert.True(
            delete.IsEnabled && delete.Focus() && ReferenceEquals(delete, Keyboard.FocusedElement),
            $"premise: the title's Delete cannot take the keys once its write has landed (on: {delete.IsEnabled}; the keys are on {Keyboard.FocusedElement})");
        using var keys = new TimedKeys(host.Shell);
        int heard = host.Announced.Count;

        PressOn(delete, keys, how, 0);
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        IInputElement? after = Keyboard.FocusedElement;

        Assert.True(asked.Count == 0, $"{how} on Delete while its row was saving asked the delete confirmation ({string.Join(" | ", asked)})");
        Assert.True(conflicts == 0, $"{how} on Delete while its row was saving asked the conflict question {conflicts} times");
        Assert.DoesNotContain(said, line => line is A11yEvent.PropertyEditConflict);
        Assert.True(
            Refusals(said) == 1,
            $"{how} on Delete while its row was saving said '{WaitForTheSave}' {Refusals(said)} times: {string.Join(" | ", said)}");
        Assert.True(ReferenceEquals(delete, after), $"{how} on Delete sent the keys to {after}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));

        read.Release();
        AwaitRepublished(properties, title);
        read.AssertHeldUntilReleased();
        ButtonBase republished = DeleteOf(host, Row(properties, "title"));
        Assert.True(republished.IsEnabled && republished.Focus(), "premise: the republished row's Delete refused the keys");
        heard = host.Announced.Count;
        PressOn(republished, keys, how, 2000);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !properties.IsLoading && properties.Rows.All(row => row.KeyIdentity != "title"), TimeSpan.FromSeconds(30)),
            $"{how} on the republished row's Delete deleted nothing");
        PumpedDispatcher.Drain();
        _ = Assert.Single(asked);
        Assert.Equal(0, Refusals(host.Announced.Skip(heard)));
        Assert.Equal(2, Volatile.Read(ref writes.Value));
        Assert.DoesNotContain("title:", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64): while a write is in flight, the row's Delete
    /// can take the keys only when the draft was unchanged at the commit: Delete is off while the
    /// draft is dirty. Enter in the unchanged field commits it, and the write is held. A press on
    /// Delete then asked the delete confirmation before it said the refusal. It says the refusal
    /// once, asks nothing, and the keys stay on Delete.</summary>
    [Fact]
    public void APressOnDeleteWhileItsRowsWriteIsInFlightSaysWaitOnceAndAsksNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        NotePropertiesViewModel properties = OpenProperties(host);
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        PropertyRowViewModel title = Row(properties, "title");
        TextBox field = RowControl<TextBox>(host, title);
        Assert.True(field.Focus() && !title.IsDirty, "premise: the title's unchanged field refused the keys");
        var asked = new List<string>();
        host.Workspace.PropertyDeleteConfirmation = (heading, _) =>
        {
            asked.Add(heading);
            return true;
        };
        int conflicts = 0;
        host.Workspace.PropertyConflictDialog = (_, _, _, _) => conflicts++;
        var writes = new StrongBox<int>();
        using HeldWork write = HoldTheWrites(tab, writes);
        Press(Key.Enter);
        Assert.True(PumpedDispatcher.PumpUntil(() => write.Entered, TimeSpan.FromSeconds(30)), "premise: Enter in the unchanged field started no write");
        host.Settle();
        ButtonBase delete = DeleteOf(host, title);
        Assert.True(
            delete.IsEnabled && delete.Focus() && ReferenceEquals(delete, Keyboard.FocusedElement),
            $"premise: the title's Delete cannot take the keys while its unchanged draft is saving (on: {delete.IsEnabled}; the keys are on {Keyboard.FocusedElement})");
        int heard = host.Announced.Count;

        Press(Key.Enter);
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        IInputElement? after = Keyboard.FocusedElement;
        write.Release();
        AwaitRepublished(properties, title);
        write.AssertHeldUntilReleased();

        Assert.True(asked.Count == 0, $"Enter on Delete while its row's write was in flight asked the delete confirmation ({string.Join(" | ", asked)})");
        Assert.Equal(0, conflicts);
        Assert.DoesNotContain(said, line => line is A11yEvent.PropertyEditConflict);
        Assert.True(
            Refusals(said) == 1,
            $"Enter on Delete while its row's write was in flight said '{WaitForTheSave}' {Refusals(said)} times: {string.Join(" | ", said)}");
        Assert.True(ReferenceEquals(delete, after), $"Enter on Delete sent the keys to {after}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));
        Assert.Contains("title: Hello", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>Plan 47 CB-46 (#2040 (a), PR 46-64; one physical press, one step): Enter held on
    /// the row's Delete while the row is saving says the refusal once. A WPF button clicks on
    /// every Enter key-down, so each repeat pressed Delete again. The keyboard's own repeats:
    /// NVDA leaves Enter on a button to the keyboard (HeldEnterRule), so it sends no pairs
    /// there.</summary>
    [Fact]
    public void AnEnterHeldOnDeleteWhileItsRowIsSavingSaysWaitOnce() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        using var sidebar = new ShownShellSidebar(host);
        host.Shell.Activate();
        (NotePropertiesViewModel properties, WorkspaceTabViewModel tab, PropertyRowViewModel title, _, _) = TitleChangedOnSave(host);
        var asked = new List<string>();
        host.Workspace.PropertyDeleteConfirmation = (heading, _) =>
        {
            asked.Add(heading);
            return true;
        };
        int conflicts = 0;
        host.Workspace.PropertyConflictDialog = (_, _, _, _) => conflicts++;
        StrongBox<int> writes = CountTheWrites(tab);
        using var read = new HeldWork(hook => properties.RefreshReadHookForTests = hook);
        Press(Key.Enter);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => read.Entered && !title.WriteInFlight, TimeSpan.FromSeconds(30)),
            "premise: the write never landed and started the republish's read");
        host.Settle();
        ButtonBase delete = DeleteOf(host, title);
        Assert.True(
            delete.IsEnabled && delete.Focus() && ReferenceEquals(delete, Keyboard.FocusedElement),
            $"premise: the title's Delete cannot take the keys once its write has landed (on: {delete.IsEnabled}; the keys are on {Keyboard.FocusedElement})");
        using var keys = new TimedKeys(host.Shell);
        int heard = host.Announced.Count;

        keys.Down(2000);
        keys.RawRepeats(2500, 6);
        keys.Up(2700);
        host.Settle();
        A11yEvent[] said = [.. host.Announced.Skip(heard)];
        IInputElement? after = Keyboard.FocusedElement;
        read.Release();
        AwaitRepublished(properties, title);
        read.AssertHeldUntilReleased();

        Assert.True(
            Refusals(said) == 1,
            $"Enter held on Delete for six repeats while its row was saving said '{WaitForTheSave}' {Refusals(said)} times, not once (the confirmation was asked {asked.Count} times)");
        Assert.True(asked.Count == 0, $"the held Enter on Delete asked the delete confirmation {asked.Count} times");
        Assert.Equal(0, conflicts);
        Assert.True(ReferenceEquals(delete, after), $"the held Enter sent the keys from Delete to {after}");
        Assert.Equal(1, Volatile.Read(ref writes.Value));
    });

    /// <summary>Enter in a list item's editor commits the row: the keys land
    /// on the same item's editor in the republished row.</summary>
    [Fact]
    public void AnEnterCommitInAListItemLandsOnTheSameItem() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        NotePropertiesViewModel properties = OpenProperties(host);
        PropertyRowViewModel colors = Row(properties, "colors");
        TextBox editor = ItemControl<TextBox>(host, "colors", 1, item => null);
        Assert.True(editor.Focus(), "premise: the item's editor refused the keys");
        editor.Text = "teal";
        List<IInputElement> changes = host.RecordFocusChanges();

        colors.CommitCommand.Execute(null);
        AwaitRepublished(properties, colors);

        var now = Assert.IsType<TextBox>(Keyboard.FocusedElement);
        var item = Assert.IsType<PropertyListItemViewModel>(now.DataContext);
        Assert.NotSame(colors, item.Row);
        Assert.Equal("colors", item.Row.KeyIdentity);
        Assert.Equal(1, item.Index);
        Assert.Equal("teal", now.Text);
        Assert.Single(changes);
    });

    /// <summary>The boolean switch commits on the click: the keys land on
    /// the same property's switch.</summary>
    [Fact]
    public void ABooleanToggleLandsOnTheSameSwitch() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        NotePropertiesViewModel properties = OpenProperties(host);
        PropertyRowViewModel done = Row(properties, "done");
        CheckBox toggle = RowControl<CheckBox>(host, done);
        Assert.True(toggle.Focus(), "premise: the switch refused the keys");
        List<IInputElement> changes = host.RecordFocusChanges();

        Click(toggle);
        AwaitRepublished(properties, done);

        var now = Assert.IsType<CheckBox>(Keyboard.FocusedElement);
        var fresh = Assert.IsType<PropertyRowViewModel>(now.DataContext);
        Assert.NotSame(done, fresh);
        Assert.Equal("done", fresh.KeyIdentity);
        Assert.True(now.IsChecked);
        Assert.Single(changes);
    });

    /// <summary>A property gone from the file under the keys (a refresh from
    /// disk): the keys land on the row now in its place — its first stop,
    /// since a switch has no text editor.</summary>
    [Fact]
    public void APropertyGoneUnderTheKeysLandsOnTheRowNowInItsPlace() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        NotePropertiesViewModel properties = OpenProperties(host);
        PropertyRowViewModel title = Row(properties, "title");
        TextBox editor = RowControl<TextBox>(host, title);
        Assert.True(editor.Focus(), "premise: the title's editor refused the keys");
        List<IInputElement> changes = host.RecordFocusChanges();

        host.Rewrite("a.md", "---\ncolors: [red, green, blue]\nsolo: [only]\ndone: false\n---\nThe body.\n");
        properties.RefreshProperties();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !properties.IsLoading && properties.Rows.Count == 3, TimeSpan.FromSeconds(30)),
            "premise: the refresh never dropped the title");
        PumpedDispatcher.Drain();

        var now = Assert.IsType<CheckBox>(Keyboard.FocusedElement);
        Assert.Equal("done", Assert.IsType<PropertyRowViewModel>(now.DataContext).KeyIdentity);
        Assert.Single(changes);
    });

    /// <summary>A refresh from disk that republishes every row while the keys
    /// rest on a property's Delete: they land on the same property's
    /// Delete, not its editor.</summary>
    [Fact]
    public void ARefreshUnderTheKeysKeepsThemOnTheSameControl() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        NotePropertiesViewModel properties = OpenProperties(host);
        PropertyRowViewModel title = Row(properties, "title");
        Assert.True(DeleteOf(host, title).Focus(), "premise: the title's Delete refused the keys");
        List<IInputElement> changes = host.RecordFocusChanges();

        host.Rewrite("a.md", Note.Replace("[red, green, blue]", "[red, green, teal]", StringComparison.Ordinal));
        properties.RefreshProperties();
        AwaitRepublished(properties, title);

        var now = Assert.IsAssignableFrom<ButtonBase>(Keyboard.FocusedElement);
        var fresh = Assert.IsType<PropertyRowViewModel>(now.DataContext);
        Assert.NotSame(title, fresh);
        Assert.Equal("title", fresh.KeyIdentity);
        Assert.Same(fresh.DeleteCommand, now.Command);
        Assert.Single(changes);
    });

    /// <summary>A property gone under the keys on its Delete: they land on
    /// the Delete of the row now in its place.</summary>
    [Fact]
    public void APropertyGoneUnderItsDeleteLandsOnTheDeleteNowInItsPlace() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        NotePropertiesViewModel properties = OpenProperties(host);
        Assert.True(DeleteOf(host, Row(properties, "title")).Focus(), "premise: the title's Delete refused the keys");
        List<IInputElement> changes = host.RecordFocusChanges();

        host.Rewrite("a.md", "---\ncolors: [red, green, blue]\nsolo: [only]\ndone: false\n---\nThe body.\n");
        properties.RefreshProperties();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !properties.IsLoading && properties.Rows.Count == 3, TimeSpan.FromSeconds(30)),
            "premise: the refresh never dropped the title");
        PumpedDispatcher.Drain();

        var now = Assert.IsAssignableFrom<ButtonBase>(Keyboard.FocusedElement);
        var neighbour = Assert.IsType<PropertyRowViewModel>(now.DataContext);
        Assert.Equal("done", neighbour.KeyIdentity);
        Assert.Same(neighbour.DeleteCommand, now.Command);
        Assert.Single(changes);
    });

    /// <summary>A property whose kind changes under the keys, and moves: the
    /// switch the keys were on is gone from its row, and they land on the
    /// same property's new editor — not on the row now at its old
    /// place.</summary>
    [Fact]
    public void APropertyWhoseKindChangesUnderTheKeysLandsOnItsNewEditor() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        NotePropertiesViewModel properties = OpenProperties(host);
        PropertyRowViewModel done = Row(properties, "done");
        Assert.True(RowControl<CheckBox>(host, done).Focus(), "premise: the switch refused the keys");
        List<IInputElement> changes = host.RecordFocusChanges();

        host.Rewrite("a.md", "---\ndone: maybe\ncolors: [red, green, blue]\nsolo: [only]\ntitle: Hello\n---\nThe body.\n");
        properties.RefreshProperties();
        AwaitRepublished(properties, done);

        var now = Assert.IsType<TextBox>(Keyboard.FocusedElement);
        var fresh = Assert.IsType<PropertyRowViewModel>(now.DataContext);
        Assert.Equal("done", fresh.KeyIdentity);
        Assert.Equal("maybe", now.Text);
        Assert.Single(changes);
    });

    /// <summary>The last property gone under the keys: the rows' list
    /// collapses with it, and the keys land on the header's Add
    /// property.</summary>
    [Fact]
    public void TheLastPropertyGoneUnderTheKeysLandsOnAddProperty() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", Note));
        NotePropertiesViewModel properties = OpenProperties(host);
        TextBox editor = RowControl<TextBox>(host, Row(properties, "title"));
        Assert.True(editor.Focus(), "premise: the title's editor refused the keys");
        List<IInputElement> changes = host.RecordFocusChanges();

        host.Rewrite("a.md", "The body, and no properties.\n");
        properties.RefreshProperties();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !properties.IsLoading && properties.Rows.Count == 0, TimeSpan.FromSeconds(30)),
            "premise: the refresh never dropped the properties");
        PumpedDispatcher.Drain();

        var now = Assert.IsAssignableFrom<FrameworkElement>(Keyboard.FocusedElement);
        Assert.Equal("PropertiesAddButton", System.Windows.Automation.AutomationProperties.GetAutomationId(now));
        Assert.Single(changes);
    });

    private const string DatedNote = "---\ndue: 2026-09-10\ntitle: Hello\n---\nThe body.\n";

    /// <summary>
    /// PR 4b's last codex check (the owner's decision): a date property's
    /// calendar commits once, when it closes. The arrows move the calendar's
    /// day without a write — each arrow wrote the note and republished every
    /// row, which closed the calendar after one step and landed the keys in
    /// the note's body. The arrows move from the row's day (a fresh WPF
    /// calendar moved them from today's). Enter closes it: ONE write, the day
    /// two arrows on, and the keys on the fresh row's date field.
    /// </summary>
    [Fact]
    public void ArrowsInTheCalendarCommitOnceWhenEnterClosesIt() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", DatedNote));
        NotePropertiesViewModel properties = OpenProperties(host, rows: 2);
        PropertyRowViewModel due = Row(properties, "due");
        StrongBox<int> writes = CountRepublications(properties);
        DatePicker picker = OpenCalendar(host, due);

        Press(Key.Right);
        Assert.Equal(new DateTime(2026, 9, 11), picker.SelectedDate);
        Press(Key.Right);
        Assert.Equal(new DateTime(2026, 9, 12), picker.SelectedDate);
        Assert.True(picker.IsDropDownOpen, "an arrow closed the calendar");
        Assert.Equal(0, writes.Value);
        List<IInputElement> changes = host.RecordFocusChanges();
        Press(Key.Enter);
        AwaitRepublished(properties, due);

        Assert.Equal(1, writes.Value);
        Assert.Contains("due: 2026-09-12", host.Read("a.md"), StringComparison.Ordinal);
        var now = Assert.IsType<DatePickerTextBox>(Keyboard.FocusedElement);
        PropertyRowViewModel fresh = Row(properties, "due");
        Assert.NotSame(due, fresh);
        Assert.Same(fresh, now.DataContext);
        Assert.Single(changes, change => ReferenceEquals(change, now));
        Assert.All(changes, change => Assert.IsType<DatePickerTextBox>(change));
    });

    /// <summary>Escape closes the calendar and puts back the day it opened
    /// on — WPF's own DatePicker restores it — so nothing is written, and the
    /// keys stay on the date field.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EscapeFromTheCalendarRevertsAndWritesNothing(bool animated) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", DatedNote));
        NotePropertiesViewModel properties = OpenProperties(host, rows: 2);
        PropertyRowViewModel due = Row(properties, "due");
        StrongBox<int> writes = CountRepublications(properties);
        if (!animated)
        {
            // With the system's animations off, the calendar's popup closes
            // at once, inside the key press, before the picker restores the
            // day it opened on.
            Assert.IsType<Popup>(RowControl<DatePicker>(host, due).Template.FindName("PART_Popup", RowControl<DatePicker>(host, due)))
                .PopupAnimation = PopupAnimation.None;
        }

        DatePicker picker = OpenCalendar(host, due);

        Press(Key.Right);
        Press(Key.Right);
        Press(Key.Escape);
        PumpedDispatcher.Drain();

        Assert.False(picker.IsDropDownOpen);
        Assert.False(properties.IsLoading, "a write started");
        Assert.Equal(0, writes.Value);
        Assert.Same(due, Row(properties, "due"));
        Assert.Equal(new DateTime(2026, 9, 10), due.DateValue);
        Assert.Equal(new DateTime(2026, 9, 10), picker.SelectedDate);
        Assert.Contains("due: 2026-09-10", host.Read("a.md"), StringComparison.Ordinal);
        Assert.IsType<DatePickerTextBox>(Keyboard.FocusedElement);
    });

    /// <summary>A day picked with the pointer closes the calendar (WPF's
    /// day-button release) and commits once.</summary>
    [Fact]
    public void APointerPickedDayCommitsOnce() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", DatedNote));
        NotePropertiesViewModel properties = OpenProperties(host, rows: 2);
        PropertyRowViewModel due = Row(properties, "due");
        StrongBox<int> writes = CountRepublications(properties);
        DatePicker picker = OpenCalendar(host, due);
        CalendarDayButton day = CalendarDays(picker).First(button => button.DataContext is DateTime { Month: 9, Day: 15 });

        day.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent,
        });
        day.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonUpEvent,
        });
        AwaitRepublished(properties, due);

        Assert.False(picker.IsDropDownOpen);
        Assert.Equal(1, writes.Value);
        Assert.Contains("due: 2026-09-15", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>A calendar closed because its picker left the tree — its
    /// tab closed under it — commits nothing: the day was never
    /// chosen.</summary>
    [Fact]
    public void ACalendarClosedWithItsTabWritesNothing() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", DatedNote));
        NotePropertiesViewModel properties = OpenProperties(host, rows: 2);
        PropertyRowViewModel due = Row(properties, "due");
        StrongBox<int> writes = CountRepublications(properties);
        DatePicker picker = OpenCalendar(host, due);
        Press(Key.Right);
        Press(Key.Right);

        host.Workspace.CloseActiveTabCommand.Execute(null);
        PumpedDispatcher.Drain();
        // A write, had the close committed, lands off the dispatcher: give
        // it time to reach the disk before reading it.
        PumpedDispatcher.PumpUntil(
            () => !host.Read("a.md").Contains("due: 2026-09-10", StringComparison.Ordinal), TimeSpan.FromSeconds(3));
        PumpedDispatcher.Drain();

        Assert.False(picker.IsDropDownOpen);
        Assert.Empty(host.Workspace.ActiveGroup.Tabs);
        Assert.Equal(0, writes.Value);
        Assert.Contains("due: 2026-09-10", host.Read("a.md"), StringComparison.Ordinal);
    });

    /// <summary>
    /// #1318's final merge (W7-7 PR 4b over PR 6 follow-up B, #1280): a
    /// save's write runs off the dispatcher now, so a calendar can close
    /// while its note is still being written. The day it commits takes the
    /// property write's own way: the row's gates, the note's write lease and
    /// a check against the row's hash, never the tab's save chain. The tab
    /// stays dirty until its save publishes, so a day picked inside the save
    /// is refused, said once, and nothing is written over the save. The
    /// save's publication rebuilds the header from the bytes it wrote. A day
    /// picked after that writes once, over the saved body.
    /// </summary>
    [Fact]
    public void ADayPickedWhileItsNoteSavesWritesNothingUntilTheSavePublishes() => RunSta(() =>
    {
        CancellationToken fact = StaThread.Current;
        const string Edit = "An edit on its way to disk.";
        using var host = new ShownShell(("a.md", DatedNote));
        NotePropertiesViewModel properties = OpenProperties(host, rows: 2);
        WorkspaceTabViewModel tab = Assert.IsType<WorkspaceTabViewModel>(host.Workspace.ActiveGroup.ActiveTab);
        tab.Text += $"\n{Edit}\n";
        Assert.True(tab.IsDirty, "premise: the edit left the tab clean");
        using var parked = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        tab.SaveWriteHookForTests = () =>
        {
            parked.Set();
            _ = Parks.Hold(release, fact);
        };
        PropertyRowViewModel due = Row(properties, "due");
        try
        {
            host.Workspace.SaveActiveCommand.Execute(null);
            Assert.True(parked.Wait(TimeSpan.FromSeconds(10)), "premise: the save's write never started");
            StrongBox<int> writes = CountRepublications(properties);
            host.Announced.Clear();

            DatePicker picker = OpenCalendar(host, due);
            Press(Key.Right);
            Press(Key.Enter);
            PumpedDispatcher.Drain();

            Assert.False(picker.IsDropDownOpen);
            Assert.True(tab.IsDirty, "the tab went clean before its save published");
            Assert.False(due.WriteInFlight, "a property write started inside the save");
            Assert.Equal(0, writes.Value);
            string during = host.Read("a.md");
            Assert.Contains("due: 2026-09-10", during, StringComparison.Ordinal);
            Assert.DoesNotContain(Edit, during, StringComparison.Ordinal);
            _ = Assert.Single(
                host.Announced.OfType<A11yEvent.HostComposed>(),
                line => line.Text.StartsWith("Save the note before editing properties.", StringComparison.Ordinal));
        }
        finally
        {
            release.Set();
        }

        Assert.True(PumpedDispatcher.PumpUntil(() => !tab.IsDirty, TimeSpan.FromSeconds(30)), "the save never published");
        AwaitRepublished(properties, due);
        string saved = host.Read("a.md");
        Assert.Contains(Edit, saved, StringComparison.Ordinal);
        Assert.Contains("due: 2026-09-10", saved, StringComparison.Ordinal);

        PropertyRowViewModel fresh = Row(properties, "due");
        StrongBox<int> after = CountRepublications(properties);
        DatePicker again = OpenCalendar(host, fresh);
        Press(Key.Right);
        DateTime picked = Assert.IsType<DateTime>(again.SelectedDate);
        Press(Key.Enter);
        AwaitRepublished(properties, fresh);

        Assert.Equal(1, after.Value);
        string written = host.Read("a.md");
        Assert.Contains("due: " + picked.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), written, StringComparison.Ordinal);
        Assert.Contains(Edit, written, StringComparison.Ordinal);
        Assert.False(tab.IsDirty);
    });

    /// <summary>Counts the header's republications: one per write, whose
    /// refresh clears and rebuilds every row.</summary>
    private static StrongBox<int> CountRepublications(NotePropertiesViewModel properties)
    {
        var count = new StrongBox<int>();
        properties.Rows.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            {
                count.Value++;
            }
        };
        return count;
    }

    /// <summary>The row's date field focused, and its calendar opened as
    /// Alt+Down opens it, the keys on the calendar's day.</summary>
    private static DatePicker OpenCalendar(ShownShell host, PropertyRowViewModel row)
    {
        DatePicker picker = RowControl<DatePicker>(host, row);
        // The picker hands the keys to its text field.
        _ = picker.Focus();
        Assert.True(picker.IsKeyboardFocusWithin, "premise: the date field refused the keys");
        picker.IsDropDownOpen = true;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => Keyboard.FocusedElement is CalendarDayButton, TimeSpan.FromSeconds(10)),
            $"premise: the calendar never took the keys ({Keyboard.FocusedElement})");
        PumpedDispatcher.Drain();
        Assert.Equal(
            picker.SelectedDate,
            Assert.IsType<CalendarDayButton>(Keyboard.FocusedElement).DataContext as DateTime?);
        return picker;
    }

    private static IEnumerable<CalendarDayButton> CalendarDays(DatePicker picker) =>
        picker.Template.FindName("PART_Popup", picker) is Popup { Child: { } calendar }
            ? ShownShell.Descendants(calendar).OfType<CalendarDayButton>()
            : [];

    /// <summary>A key press on the element holding the keys, as the keyboard
    /// raises it: the preview, then — unless it was handled — the key
    /// down.</summary>
    private static void Press(Key key)
    {
        var target = Assert.IsAssignableFrom<UIElement>(Keyboard.FocusedElement);
        PresentationSource source = PresentationSource.FromVisual(target)
            ?? throw new Xunit.Sdk.XunitException("the keys are on an element out of the tree");
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(preview);
        if (!preview.Handled)
        {
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
        }

        PumpedDispatcher.Drain();
    }

    /// <summary>The note's Properties header, expanded, with its rows
    /// published.</summary>
    private static NotePropertiesViewModel OpenProperties(ShownShell host, int rows = 4)
    {
        host.Workspace.OpenPath("a.md");
        host.Settle();
        NotePropertiesViewModel properties = host.Workspace.ActiveGroup.ActiveTab?.Properties
            ?? throw new Xunit.Sdk.XunitException("premise: the markdown tab has no Properties header");
        properties.IsExpanded = true;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !properties.IsLoading && properties.Rows.Count == rows, TimeSpan.FromSeconds(30)),
            $"premise: the header published {properties.Rows.Count} rows");
        host.Settle();
        return properties;
    }

    private static PropertyRowViewModel Row(NotePropertiesViewModel properties, string key) =>
        properties.Rows.Single(row => row.KeyIdentity == key);

    /// <summary>A shown control of a property's row, by its type.</summary>
    private static T RowControl<T>(ShownShell host, PropertyRowViewModel row)
        where T : FrameworkElement =>
        ShownShell.Descendants(host.Shell).OfType<T>().Single(control => control.IsVisible && ReferenceEquals(control.DataContext, row));

    /// <summary>Whether <paramref name="control"/> was built by <paramref name="template"/>:
    /// an item presenter above it shows its row with that template.</summary>
    private static bool IsAPartOf(DependencyObject control, object template)
    {
        for (DependencyObject? at = control; at is not null; at = System.Windows.Media.VisualTreeHelper.GetParent(at))
        {
            if (at is ContentPresenter presenter && ReferenceEquals(presenter.ContentTemplate, template))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A property's shown Delete.</summary>
    private static ButtonBase DeleteOf(ShownShell host, PropertyRowViewModel row) =>
        ShownShell.Descendants(host.Shell).OfType<ButtonBase>().Single(button =>
            button.IsVisible && ReferenceEquals(button.DataContext, row) && ReferenceEquals(button.Command, row.DeleteCommand));

    /// <summary>A property's shown Save: PropertyRowTemplate's button bound to the row's
    /// CommitCommand.</summary>
    private static Button SaveOf(ShownShell host, PropertyRowViewModel row) =>
        (Button)ShownShell.Descendants(host.Shell).OfType<ButtonBase>().Single(button =>
            button.IsVisible && ReferenceEquals(button.DataContext, row) && ReferenceEquals(button.Command, row.CommitCommand));

    /// <summary>The note's Properties header open, its title changed in the title's field, and the
    /// keys on the title's Save.</summary>
    private static (NotePropertiesViewModel Properties, WorkspaceTabViewModel Tab, PropertyRowViewModel Title, TextBox Field, Button Save) TitleChangedOnSave(ShownShell host)
    {
        NotePropertiesViewModel properties = OpenProperties(host);
        WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
        PropertyRowViewModel title = Row(properties, "title");
        TextBox field = RowControl<TextBox>(host, title);
        field.Text = "Hello there";
        host.Settle();
        Button save = SaveOf(host, title);
        Assert.True(
            save.IsEnabled && save.Focus() && ReferenceEquals(save, Keyboard.FocusedElement),
            $"premise: the title's Save refused the keys (they are on {Keyboard.FocusedElement})");
        return (properties, tab, title, field, save);
    }

    /// <summary>The delete confirmations the workspace asks, each answered yes, and its conflict
    /// questions, counted.</summary>
    private static (List<string> Asked, StrongBox<int> Conflicts) CountTheQuestions(ShownShell host)
    {
        var asked = new List<string>();
        var conflicts = new StrongBox<int>();
        host.Workspace.PropertyDeleteConfirmation = (heading, _) =>
        {
            asked.Add(heading);
            return true;
        };
        host.Workspace.PropertyConflictDialog = (_, _, _, _) => conflicts.Value++;
        return (asked, conflicts);
    }

    /// <summary>The Add property sheet opened, with <paramref name="key"/> typed and the keys in its
    /// key field.</summary>
    private static void OpenTheAddSheetOn(ShownShell host, string key)
    {
        host.Workspace.OpenAddPropertySheet();
        TextBox field = host.Shell.AddPropertyKeyTextBox;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => field.IsKeyboardFocused, TimeSpan.FromSeconds(10)),
            $"premise: the sheet did not take the keys (they are on {Keyboard.FocusedElement})");
        field.Text = key;
        host.Settle();
    }

    /// <summary>The note's property writes, counted as each reaches the tab's write seam, before
    /// the session call.</summary>
    private static StrongBox<int> CountTheWrites(WorkspaceTabViewModel tab)
    {
        var writes = new StrongBox<int>();
        tab.PropertyWriteHookForTests = () => Interlocked.Increment(ref writes.Value);
        return writes;
    }

    /// <summary>The same, and each write held at the seam until the hold is released.</summary>
    private static HeldWork HoldTheWrites(WorkspaceTabViewModel tab, StrongBox<int> writes) =>
        new(hook => tab.PropertyWriteHookForTests = () =>
        {
            _ = Interlocked.Increment(ref writes.Value);
            hook?.Invoke();
        });

    /// <summary>One press on <paramref name="button"/>, which holds the keys: Enter or Space
    /// through the window's keyboard at <paramref name="at"/> ms, or UI Automation's
    /// Invoke.</summary>
    private static void PressOn(ButtonBase button, TimedKeys keys, string how, int at)
    {
        switch (how)
        {
            case "Enter":
                keys.Down(at);
                keys.Up(at + 80);
                break;
            case "Space":
                keys.Down(at, Key.Space);
                keys.Up(at + 80, Key.Space);
                break;
            case "Invoke":
                ((IInvokeProvider)new ButtonAutomationPeer((Button)button).GetPattern(PatternInterface.Invoke)).Invoke();
                PumpedDispatcher.Drain();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(how), how, "a press is Enter, Space or Invoke");
        }
    }

    /// <summary>How many times <paramref name="said"/> holds the refusal.</summary>
    private static int Refusals(IEnumerable<A11yEvent> said) =>
        said.Count(line => line is A11yEvent.HostComposed { Text: WaitForTheSave });

    /// <summary>A shown control of a list item, by its type and — for a
    /// button — its command.</summary>
    private static T ItemControl<T>(ShownShell host, string key, int index, Func<PropertyListItemViewModel, ICommand?> command)
        where T : FrameworkElement =>
        ShownShell.Descendants(host.Shell).OfType<T>().Single(control =>
            control.IsVisible
            && control.DataContext is PropertyListItemViewModel item
            && item.Row.KeyIdentity == key
            && item.Index == index
            && (command(item) is not { } expected || control is ButtonBase { Command: var bound } && ReferenceEquals(bound, expected)));

    /// <summary>Waits for the commit's write and the refresh that
    /// republishes <paramref name="row"/>'s property.</summary>
    private static void AwaitRepublished(NotePropertiesViewModel properties, PropertyRowViewModel row)
    {
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => !properties.IsLoading
                    && properties.Rows.FirstOrDefault(fresh => fresh.KeyIdentity == row.KeyIdentity) is { } fresh
                    && !ReferenceEquals(fresh, row),
                TimeSpan.FromSeconds(30)),
            $"the commit of {row.KeyIdentity} never republished the rows");
        PumpedDispatcher.Drain();
    }

    /// <summary>A click, as a key press or the pointer makes it: the button's
    /// own OnClick (a toggle flips, then the command runs).</summary>
    private static void Click(ButtonBase button) =>
        (typeof(ButtonBase).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("ButtonBase.OnClick is gone")).Invoke(button, null);

    private static void RunSta(Action body)
    {
        Func<bool> priorOverlayProbe = CanvasSurfaceView.ShellOverlayIsOpen;
        try
        {
            StaThread.RunPumped(body, TimeSpan.FromSeconds(90), "STA test body timed out.");
        }
        finally
        {
            CanvasSurfaceView.ShellOverlayIsOpen = priorOverlayProbe;
        }
    }
}
