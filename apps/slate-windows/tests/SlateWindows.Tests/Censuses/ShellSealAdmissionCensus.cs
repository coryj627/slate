// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later
//
// #1275 (codex round 6, owner decision): while the palette is sealed — open
// or closed — only Escape acts, and ONE check says so: MainWindow.SealTakes.
// The window is the root of every input route in the shell's tree, so its
// preview handlers run before any element's, and a key, text or pointer
// press the check marks handled reaches no later handler, no input binding,
// no access key and no menu mode. The census keeps that true as the shell
// grows: the seal is read nowhere but the check (and the reviewed waits
// that admit no input, SealReadersAllowed); every input handler the
// window declares, in XAML or in code, is the check and nothing else (the
// two key routes call it first and return, and the Alt+numpad record is
// pinned to its body); and nothing in the shell listens
// past a handled input or ahead of the routed events, where the check could
// not reach it.
//
// A past-handled class handler on a BUBBLING mouse event is unreachable
// under the seal: WPF's MouseDevice raises no bubbling twin for a preview the
// admission handled (dotnet/wpf MouseDevice.cs, the PostProcessInput arms
// that raise MouseDown/MouseUp/MouseWheel only for an unhandled preview), so
// only preview-side class handlers need the seal's own (MainWindow.Seal.cs).
// WB-15 (#1313, #1307) adds the departure observer's call graph, the one
// HWND hook, the window's input overrides and the owned-window guard.
// Plan 47 CB-38 (#1695) adds a touch's own events and the three drag
// previews to the routes, a drag's arguments to what counts as input, and
// the touch and stylus hooks to what sees input ahead of the routes.
// #2096 adds the one input-manager hook the owner allowed (2026-12-16;
// contract 40 AR-49 and the #1275 record carry the call): RestingPointerHold's
// read before a press, pinned with every part of its own code.
// #2103 adds the window's bubbling key-up route, the second key route: it
// takes a bare Alt's or F10's release under a modal surface, and calls the
// admission first as the preview key route does. Its red team's H1 adds the
// one window input handler that neither is the admission nor calls it: the
// Alt+numpad record, pinned to its whole body, which marks nothing handled.
// #2180 adds the handlers WPF runs for a pointer it reads again, ahead of the
// admission (a capture change, an activation, the #2096 read before a press):
// every mouse move, enter, leave and cursor-query handler in the shell, and
// what it calls, moves no keys, runs no command and speaks nothing.

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace SlateWindows.Tests.Censuses;

[Trait("census", "shell-seal-admission")]
public sealed class ShellSealAdmissionCensus
{
    private const string Admission = "SealTakes";
    /// <summary>The window's two key routes, each of which calls the admission first and
    /// returns: the preview route for a press, and the bubbling route that takes a bare Alt's
    /// or F10's release under a modal surface (#2103), which a release must reach unhandled
    /// for WPF's menu mode to see it.</summary>
    private static readonly string[] KeyRoutes = ["Window_PreviewKeyDown", "Window_KeyUp"];

    /// <summary>#2103's red team, H1: the window's input handlers that record and do nothing
    /// else, each pinned to its whole body. The Alt+numpad record hears the composition WPF
    /// begins or updates for a counted key of an Alt+numpad entry and sets one field; it marks
    /// nothing handled, so the composition goes on as it came, sealed or not, and the key's
    /// release is what the key routes decide. Under the seal the admission takes every key,
    /// so WPF counts none. Plan 47 CB-46, 46-51b (#2190): the record of the keys leaving the
    /// window hears them go to another source and ends a hold's mark; it marks nothing
    /// handled, moves no focus and says nothing. Any other body under its name is an
    /// offender.</summary>
    private static readonly Dictionary<string, string> RecordOnlyHandlers = new()
    {
        ["Window_AltNumpadEntryCounted"] =
            "{if(e.TextComposition.GetType()==typeof(TextComposition)"
            + "&&e.TextComposition.AutoComplete==TextCompositionAutoComplete.Off"
            + "&&(Keyboard.Modifiers&ModifierKeys.Alt)!=0){_altNumpadEntry=true;}}",
        ["Window_KeysWentToAnotherSource"] =
            "{if(senderisDependencyObjectwindow&&e.NewFocusisDependencyObjectkeys"
            + "&&PresentationSource.FromDependencyObject(keys)!=PresentationSource.FromDependencyObject(window))"
            + "{_waitSaidThisHold.Forget();}}",
    };

    /// <summary>The window's preview input routes the admission must hold at
    /// least: keys down and up (the Apps key opens a context menu on its
    /// release), text that arrives without a key, pointer press and
    /// release, the wheel (a graph pans and zooms on it, codex round 7),
    /// a touch's own events (a list pans from them, and a drag it pans
    /// promotes no press, plan 47 CB-38) and the three drag previews (a drop
    /// from another app lands in the shell, a disabled one included,
    /// CB-38).</summary>
    private static readonly string[] RequiredGates =
    [
        "PreviewKeyDown", "PreviewKeyUp", "PreviewTextInput", "PreviewMouseDown", "PreviewMouseUp", "PreviewMouseWheel",
        "PreviewTouchDown", "PreviewTouchMove", "PreviewTouchUp", "PreviewDragEnter", "PreviewDragOver", "PreviewDrop",
    ];

    /// <summary>The double-click events WPF's <c>Control</c> raises FRESH from
    /// a press it saw past handled; the seal's class handler takes both, and
    /// only it may register for them.</summary>
    private static readonly string[] DoubleClickEvents =
        ["Control.PreviewMouseDoubleClickEvent", "Control.MouseDoubleClickEvent"];

    /// <summary>The shell's reads of a press's click count, each reviewed:
    /// none can run for a press the admission took.</summary>
    private static readonly Dictionary<(string File, string Method), string> ClickCountAllowed = new()
    {
        [("GraphDiagramView.cs", "OnMouseLeftButtonDown")] =
            "an override WPF calls only for an unhandled press",
        [("MainWindow.Templates.cs", "TemplateNameCreate_PreviewMouseLeftButtonDown")] =
            "an instance handler XAML attaches, which a handled press never reaches",
    };

    /// <summary>The listeners allowed past a handled input, each with why it
    /// cannot act under the seal.</summary>
    private static readonly Dictionary<(string File, string RoutedEvent), string> PastHandledAllowed = new()
    {
        [("MainWindow.xaml.cs", "AccessKeyManager.AccessKeyPressedEvent")] =
            "the seal's own access-key gate: it must see a candidate a menu item already answered",
        [("MainWindow.xaml.cs", "Keyboard.LostKeyboardFocusEvent")] =
            "plan 47 CB-46, 46-51b (#2190) record only: Window_KeysWentToAnotherSource ends a hold's mark when the keys go "
            + "to another source; it marks nothing handled, moves no focus and says nothing, so it acts on nothing the seal "
            + "took; handled-too because a focus move an element marked handled must still end the mark",
        [("ShellSeal.cs", "AccessKeyManager.AccessKeyPressedEvent")] =
            "the owned window's access-key gate: the shell's own reason, in a modeless window the shell admitted (WB-15)",
        [("SlateTextEditor.cs", "TextCompositionManager.PreviewTextInputStartEvent")] =
            "IME composition tracking only (IsComposing); a taken key never reaches the IME",
        [("SlateTextEditor.cs", "TextCompositionManager.TextInputEvent")] =
            "IME composition tracking only (IsComposing); a taken key never reaches the IME",
        [("BaseSurfaceView.cs", "Keyboard.PreviewKeyDownEvent")] =
            "plan 47 CB-35b record P only: RecordAPress sets or clears this surface's own record of a Tab pressed outside its "
            + "grid, and forgets the tab header it heard; it marks nothing handled, moves no focus and says nothing, so it acts "
            + "on nothing the seal took; handled-too because a press the shell handled must still clear the record",
        [("BaseSurfaceView.cs", "Mouse.PreviewMouseDownEvent")] =
            "plan 47 CB-35b records P and W only: ForgetTheRecordsOnAMousePress clears this surface's own records; it marks "
            + "nothing handled, moves no focus and says nothing, so it acts on nothing the seal took; handled-too because a "
            + "press the shell handled must still clear the records",
        [("BaseSurfaceView.cs", "Keyboard.GotKeyboardFocusEvent")] =
            "plan 47 CB-35b record W only: ForgetTheHeaderOnceItHoldsTheKeys forgets the tab header this surface heard once a "
            + "header holds the keys; it marks nothing handled, moves no focus and says nothing, so it acts on nothing the seal "
            + "took; handled-too because a focus move the shell handled must still clear the record",
    };

    /// <summary>Class handlers for a BUBBLING input event, each reviewed. One
    /// runs ahead of its element's own handlers, never ahead of the window's
    /// preview route, which the admission holds. Under real input a handled
    /// preview has no bubbling twin at all (WPF's MouseDevice raises none);
    /// the rule that such a handler is registered without
    /// <c>handledEventsToo</c> (the census checks) keeps it out of every
    /// other raise of the twin as well — a synthetic one carries the
    /// preview's handled state.</summary>
    private static readonly Dictionary<(string File, string RoutedEvent), string> BubblingClassHandlersAllowed = new()
    {
        [("SelectorFocus.cs", "Mouse.MouseDownEvent")] =
            "W7-7 PR 4's click rule (R-5, OD-11c): a press on a populated list's empty area lands a row; "
            + "held by CommandPaletteTests.AClickOnAListsEmptyAreaMovesNoKeysUnderTheSeal",
    };

    /// <summary>Class handlers for routed events that carry no key, text or
    /// pointer — a keyboard FOCUS change — each with why it cannot act on
    /// input the admission took (file-scoped: the same registration anywhere
    /// else is an offender). A focus change is not an input the admission
    /// takes: under the seal no key or press reaches the shell to move focus,
    /// so what these see is a change the shell itself made — a running
    /// command's rebuild taking the focused element away — and the guard lands
    /// the keys, as it must then too.</summary>
    private static readonly Dictionary<(string File, string RoutedEvent), string> ClassHandlerAllowed = new()
    {
        [("RegionFocusGuard.cs", "Keyboard.GotKeyboardFocusEvent")] =
            "W7-7 PR 4b's guard (R-5, S3): records the scopes the focused element is in",
        [("RegionFocusGuard.cs", "Keyboard.PreviewGotKeyboardFocusEvent")] =
            "W7-7 PR 4b's guard: lands keys stranded by an element that went away, inside WPF's re-evaluation",
        [("RegionFocusGuard.cs", "Keyboard.PreviewLostKeyboardFocusEvent")] =
            "W7-7 PR 4b's guard: tells a direct focus request from WPF's re-evaluation",
        [("EditorLandingSlot.cs", "Keyboard.GotKeyboardFocusEvent")] = FocusDepartureObserver,
        [("EditorLandingSlot.cs", "Keyboard.LostKeyboardFocusEvent")] = FocusDepartureObserver,
    };

    /// <summary>The input-manager hooks allowed, each reviewed: the one subscription named
    /// here, in its own file, to a handler whose body is exactly its reviewed text
    /// (<see cref="InputManagerHookBodies"/>). Any other hook, or this one changed, is an
    /// offender.</summary>
    private static readonly Dictionary<(string File, string Handler), string> InputManagerHooksAllowed = new()
    {
        [("RestingPointerHold.cs", "ReadBeforeAPress")] =
            "#2096 (owner's call, 2026-12-16): while a resting-pointer hold lasts, every press has WPF read "
            + "what lies under the pointer first. The handler marks nothing handled, cancels nothing and takes "
            + "no press: the press goes on to WPF's own test and its routes as it came. With no hold on its "
            + "thread the hook does nothing. With one, the read can raise a move or a mouse-over change, as "
            + "WPF's own reads on a capture change do, and a move reaches the hold's OnMove. What the shell's "
            + "move, enter, leave and cursor-query handlers may do there, and what they call, is pinned by "
            + "NoPointerHandlerMovesTheKeysRunsACommandOrSpeaks (#2180).",
    };

    /// <summary>The file that holds the one allowed input-manager hook, and its owning type.</summary>
    private const string InputManagerHookFile = "RestingPointerHold.cs";
    private const string InputManagerHookOwner = "RestingPointerHold";

    /// <summary>The hook's own code besides its handler, token for token: the holds it reads,
    /// the once-per-thread guard that subscribes it, and the read it makes through
    /// <c>MouseForTests</c> down to WPF's <c>Mouse.Synchronize</c>. Each is pinned and declared
    /// once. What WPF's read then raises (a move, a mouse-over change) reaches handlers these
    /// parts don't pin, such as the hold's OnMove; <see cref="PointerHandlerOffenders"/>
    /// judges those (#2180).</summary>
    private static readonly Dictionary<string, string> InputManagerHookParts = new()
    {
        ["Holds"] = "privatestaticreadonlyConditionalWeakTable<UIElement,Hold>Holds=new();",
        ["IHeldMouse"] = "internalinterfaceIHeldMouse{voidSynchronize();}",
        ["t_mouseForTests"] = "[ThreadStatic]privatestaticIHeldMouse?t_mouseForTests;",
        ["MouseForTests"] = "internalstaticIHeldMouseMouseForTests{get=>t_mouseForTests??WpfMouse.Instance;set=>t_mouseForTests=value;}",
        ["t_readsBeforeAPress"] = "[ThreadStatic]privatestaticboolt_readsBeforeAPress;",
        ["if(!t_readsBeforeAPress)"] =
            "if(!t_readsBeforeAPress){t_readsBeforeAPress=true;InputManager.Current.PreProcessInput+=ReadBeforeAPress;}",
        ["WpfMouse"] =
            "privatesealedclassWpfMouse:IHeldMouse{internalstaticreadonlyWpfMouseInstance=new();"
            + "publicvoidSynchronize()=>Mouse.Synchronize();}",
    };

    /// <summary>The symbols the pinned parts and the handler were reviewed binding to, each
    /// exactly: .NET's and WPF's from outside the shell, and the hook's own members.</summary>
    private static readonly HashSet<string> InputManagerHookBindings =
    [
        "SlateWindows.RestingPointerHold.Hold",
        "SlateWindows.RestingPointerHold.Holds",
        "SlateWindows.RestingPointerHold.IHeldMouse",
        "SlateWindows.RestingPointerHold.IHeldMouse.Synchronize()",
        "SlateWindows.RestingPointerHold.MouseForTests",
        "SlateWindows.RestingPointerHold.ReadBeforeAPress(object, System.Windows.Input.PreProcessInputEventArgs)",
        "SlateWindows.RestingPointerHold.t_mouseForTests",
        "SlateWindows.RestingPointerHold.t_readsBeforeAPress",
        "SlateWindows.RestingPointerHold.WpfMouse",
        "SlateWindows.RestingPointerHold.WpfMouse.Instance",
        "System.Collections.Generic.KeyValuePair<TKey, TValue>",
        "System.Collections.Generic.KeyValuePair<TKey, TValue>.Key",
        "System.Runtime.CompilerServices.ConditionalWeakTable<TKey, TValue>",
        "System.ThreadStaticAttribute.ThreadStaticAttribute()",
        "System.Windows.Input.InputManager",
        "System.Windows.Input.InputManager.Current",
        "System.Windows.Input.InputManager.PreProcessInput",
        "System.Windows.Input.Mouse",
        "System.Windows.Input.Mouse.PreviewMouseDownEvent",
        "System.Windows.Input.Mouse.Synchronize()",
        "System.Windows.Input.NotifyInputEventArgs.StagingItem",
        "System.Windows.Input.PreProcessInputEventArgs",
        "System.Windows.Input.StagingAreaInputItem.Input",
        "System.Windows.RoutedEventArgs.RoutedEvent",
        "System.Windows.Threading.Dispatcher.CheckAccess()",
        "System.Windows.Threading.DispatcherObject.Dispatcher",
        "System.Windows.UIElement",
    ];

    /// <summary>The fields and the property only the pinned parts may name.</summary>
    private static readonly HashSet<string> InputManagerHookState = ["t_mouseForTests", "MouseForTests", "t_readsBeforeAPress"];

    /// <summary>The reviewed bodies of <see cref="InputManagerHooksAllowed"/>' handlers, token
    /// for token.</summary>
    private static readonly Dictionary<(string File, string Handler), string> InputManagerHookBodies = new()
    {
        [("RestingPointerHold.cs", "ReadBeforeAPress")] =
            "{if(e.StagingItem.Input.RoutedEvent!=Mouse.PreviewMouseDownEvent){return;}"
            + "foreach(KeyValuePair<UIElement,Hold>heldinHolds){if(held.Key.Dispatcher.CheckAccess())"
            + "{MouseForTests.Synchronize();return;}}}",
    };

    /// <summary>The shell's reads of the seal outside the admission, each
    /// reviewed: a wait that admits no input — it runs nothing while the seal
    /// holds, and nothing it runs is a key, text or pointer press.</summary>
    private static readonly Dictionary<(string File, string Member), string> SealReadersAllowed = new()
    {
        [("MainWindow.xaml.cs", "ExternalActivationMustWait")] =
            "WB-9 (#1296, AR-48): the single-instance handoff is no input route; it waits while the seal "
            + "holds and runs from SealReleased once it lifts — held by "
            + "MainWindowHandoffTests.AHandoffWhileAPaletteCommandIsSealedWaitsForTheSeal",
    };

    /// <summary>W7-7 PR 8's one departure observer (contract 40 OD-12).</summary>
    private const string FocusDepartureObserver =
        "a focus-change notification, raised by a focus move — never by a key, text or pointer reaching a "
        + "handler; the observer only lets go of the window's held editor landing or notes its entry, and tells "
        + "its window the keys moved, which the modal presentation reads (the editor popover is a modal surface "
        + "while the keys are in it, CB-38b): it runs no command, moves no focus and speaks nothing";

    private sealed record Unit(string Name, CompilationUnitSyntax Root);

    [Fact]
    public void TheSealIsReadOnlyByTheAdmission()
    {
        List<Unit> shell = ShellUnits().ToList();
        Assert.True(shell.Count > 50, "the census found almost no shell source — the discovery is broken");
        Assert.True(
            shell.Any(unit => unit.Name == "MainWindow.Seal.cs"),
            "MainWindow.Seal.cs is gone — the admission's home moved without the census");

        List<string> offenders = SealReaderOffenders(shell);
        Assert.True(
            offenders.Count == 0,
            "the palette's seal is read outside the shell's one admission check (a second check is a route "
            + "the admission does not govern, and a branch that forgets it bypasses the seal):\n  "
            + string.Join("\n  ", offenders));
        foreach ((string file, string member) in SealReadersAllowed.Keys)
        {
            Unit unit = Assert.Single(shell, candidate => candidate.Name == file);
            Assert.True(
                unit.Root.DescendantNodes().OfType<PropertyDeclarationSyntax>()
                    .Any(p => p.Identifier.ValueText == member && p.DescendantNodes().Any(IsSealReference)),
                $"{file}: {member} is allowed to read the seal but no longer does");
        }

        // The check itself: unsealed it takes nothing; sealed it takes the
        // input — after T9's Escape — and says so.
        MethodDeclarationSyntax check = CSharpSource.Load("MainWindow.Seal.cs").Method(Admission);
        SyntaxList<StatementSyntax> statements = check.Body!.Statements;
        Assert.Equal("if(!_viewModel.Palette.IsSealed){returnfalse;}", CSharpSource.Normalize(statements[0]));
        Assert.Equal(
            ["input.Handled=true;", "returntrue;"],
            statements.Skip(statements.Count - 2).Select(statement => CSharpSource.Normalize(statement)).ToArray());
    }

    [Theory]
    [InlineData("Window_PreviewKeyDown")]
    [InlineData("Window_KeyUp")]
    public void TheKeyRouteCallsTheAdmissionFirst(string keyRoute)
    {
        Assert.Contains(keyRoute, KeyRoutes);
        MethodDeclarationSyntax route = CSharpSource.Load("MainWindow.xaml.cs").Method(keyRoute);
        Assert.Equal(
            "if(SealTakes(e)){return;}",
            CSharpSource.Normalize(Assert.IsAssignableFrom<StatementSyntax>(route.Body?.Statements.FirstOrDefault())));
    }

    [Fact]
    public void EveryInputHandlerTheWindowDeclaresIsTheAdmission()
    {
        XElement window = XDocument.Load(
            Path.Combine(SourceText.ShellSourceRoot(), "MainWindow.xaml"), LoadOptions.SetLineInfo).Root!;
        List<Unit> sources = WindowUnits().ToList();
        Assert.True(sources.Count > 5, "the census found almost no MainWindow partials — the discovery is broken");

        (List<string> offenders, HashSet<string> gated) = WindowRouteOffenders(window, sources);
        Assert.True(
            offenders.Count == 0,
            "window-level input routes that do not go through the seal's admission:\n  "
            + string.Join("\n  ", offenders));
        Assert.True(
            RequiredGates.All(gated.Contains),
            "the window no longer gates " + string.Join(", ", RequiredGates.Where(gate => !gated.Contains(gate)))
            + " through the admission — that input reaches the shell under the seal");

        // The access-key gate listens past handled: a menu item's own answer
        // marks the event handled before it reaches the window.
        InvocationExpressionSyntax accessKeys = Assert.Single(
            Registrations(sources),
            invocation => invocation.ArgumentList.Arguments.Count > 0
                && CSharpSource.Normalize(invocation.ArgumentList.Arguments[0].Expression)
                    == "AccessKeyManager.AccessKeyPressedEvent");
        Assert.True(
            PastHandled(accessKeys),
            "the access-key gate no longer listens past handled — a menu item's answer hides its candidate from the seal");

        // Plan 47 CB-46, 46-51b (#2190): the window hears the keys leave for another source,
        // past handled, so a hold's mark ends when a context menu takes them even where an
        // element marked the move handled. The fact that measures it wires the handler on its
        // own host window, so the window's own registration is pinned here.
        InvocationExpressionSyntax keysLeaving = Assert.Single(
            Registrations(sources),
            invocation => invocation.ArgumentList.Arguments.Count > 0
                && CSharpSource.Normalize(invocation.ArgumentList.Arguments[0].Expression)
                    == "Keyboard.LostKeyboardFocusEvent");
        Assert.Equal(
            "newKeyboardFocusChangedEventHandler(Window_KeysWentToAnotherSource)",
            CSharpSource.Normalize(keysLeaving.ArgumentList.Arguments[1].Expression));
        Assert.True(
            PastHandled(keysLeaving),
            "the window no longer hears the keys leave past handled, so a focus move an element marked handled keeps a hold's mark");
    }

    /// <summary>
    /// Plan 47 CB-46, PR 46-17b (#2218): the window's access-key gate is exactly the seal,
    /// then the topmost surface. <see cref="CheckHandler"/> reads only the gate's first
    /// condition, so it admits any arm after it; this pins the whole body and the helper it
    /// asks (<see cref="AccessKeyGateBodies"/>). The seal stays first, a candidate outside a
    /// sheet or an overlay loses its target, and so does a candidate inside whose target lies
    /// outside (a label's); a candidate inside with its target inside keeps it, the editor
    /// popover is no such surface, and UI Automation's reads, which carry no key, are
    /// answered as before.
    /// </summary>
    [Fact]
    public void TheAccessKeyGateIsTheSealThenTheTopmostSurfaceExactly()
    {
        string real = File.ReadAllText(Path.Combine(SourceText.ShellSourceRoot(), AccessKeyGateFile));
        List<string> offenders = AccessKeyGateOffenders(Parse(real));
        Assert.True(
            offenders.Count == 0,
            "the window's access-key gate is not its reviewed shape:\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>
    /// Each change planted in the gate's own file is refused: a surface check ahead of the
    /// seal, an arm that clears a candidate inside the surface or every candidate, an arm
    /// that gives a target, a helper that answers UI Automation's reads too, judges the
    /// editor popover as a sheet, refuses the candidates inside, or keeps a target that lies
    /// outside. The real file is clean first, so each finding is the planted change.
    /// </summary>
    [Theory]
    [InlineData("the surface check ahead of the seal",
        "if (SealTakes(e))\n        {\n            e.Target = null;\n        }\n        else if (IsBehindTheTopmostSurface(e))",
        "if (IsBehindTheTopmostSurface(e))\n        {\n            e.Target = null;\n        }\n        else if (SealTakes(e))")]
    [InlineData("an arm that clears a candidate inside the surface",
        "else if (IsBehindTheTopmostSurface(e))",
        "else if (!IsBehindTheTopmostSurface(e))")]
    [InlineData("an arm that clears every candidate",
        "else if (IsBehindTheTopmostSurface(e))",
        "else")]
    [InlineData("an arm that gives a target",
        "else if (IsBehindTheTopmostSurface(e))\n        {\n            e.Target = null;",
        "else if (IsBehindTheTopmostSurface(e))\n        {\n            e.Target = SettingsCloseButton;")]
    [InlineData("a helper that answers UI Automation's reads too",
        "e.Key is not null\n        && ",
        "")]
    [InlineData("a helper that judges the editor popover as a sheet",
        "        && IsASheetOrAnOverlay(top)\n",
        "")]
    [InlineData("a helper that refuses the candidates inside",
        "&& !(_openingLandings.TryGetValue(",
        "&& (_openingLandings.TryGetValue(")]
    [InlineData("a helper that keeps a target that lies outside",
        "\n            && (e.Target is null || IsWithin(e.Target, opening.Surface))",
        "")]
    public void TheAccessKeyGateRefusesEachPlantedChange(string bypass, string from, string to)
    {
        string real = File.ReadAllText(Path.Combine(SourceText.ShellSourceRoot(), AccessKeyGateFile));
        Assert.Empty(AccessKeyGateOffenders(Parse(real)));

        List<string> found = AccessKeyGateOffenders(Parse(PlantedText(AccessKeyGateFile, from, to)));
        Assert.True(found.Count > 0, $"the census admitted {bypass} in the window's access-key gate");
    }

    /// <summary>
    /// Plan 47 CB-46, PR 46-17b (#2218): the access-key gate admits a key press only inside
    /// the root its surface's opening landing recorded, so each root is pinned as well as
    /// the gate. Each of the seventeen sheets and overlays records its landing once, with the
    /// element <c>MainWindow.xaml</c> names for it as its root
    /// (<see cref="OpeningLandingRootOf"/>); the one-stop forwarder and the registration
    /// pass that root on unchanged; and <c>IsASheetOrAnOverlay</c> admits every surface but
    /// the editor popover. A wider root, the workspace say, would let every access key
    /// behind that surface through, and no fact would see it.
    /// </summary>
    [Fact]
    public void EachOpeningLandingRecordsItsSurfacesOwnRoot()
    {
        List<string> offenders = OpeningLandingRootOffenders(ShellUnits(), WindowXamlNames());
        Assert.True(
            offenders.Count == 0,
            "an opening landing does not record its surface's own root:\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>
    /// Each change planted in the shell's own sources is refused: a surface recorded with
    /// the workspace or the window's content as its root, a surface recorded as another, a
    /// forwarder or a registration that passes on another root, and the editor popover
    /// admitted as a sheet. The real sources are clean first, so each finding is the
    /// planted change.
    /// </summary>
    [Theory]
    [InlineData("Settings recorded with the workspace as its root", "MainWindow.Settings.cs",
        "ModalSurface.Settings,\n                SettingsOverlay,",
        "ModalSurface.Settings,\n                WorkspaceRoot,")]
    [InlineData("search recorded with the window's content as its root", "MainWindow.Search.cs",
        "ModalSurface.SearchOverlay,\n                SearchOverlay,",
        "ModalSurface.SearchOverlay,\n                (FrameworkElement)Content,")]
    [InlineData("Move To recorded as Settings", "MainWindow.MoveTo.cs",
        "ModalSurface.MoveTo,\n                MoveToOverlay,",
        "ModalSurface.Settings,\n                SettingsOverlay,")]
    [InlineData("the one-stop forwarder passing on another root", "MainWindow.Citations.cs",
        "LandInOpeningSurface(which, surface, stop, stop.Focus, stillOpen);",
        "LandInOpeningSurface(which, (FrameworkElement)Content, stop, stop.Focus, stillOpen);")]
    [InlineData("the registration storing another root", "MainWindow.OpeningLandings.cs",
        "_openingLandings[which] = new OpeningLanding(\n            surface,",
        "_openingLandings[which] = new OpeningLanding(\n            (FrameworkElement)Content,")]
    [InlineData("the editor popover admitted as a sheet", "MainWindow.ShellRegions.cs",
        "topmost is { } surface && surface != ModalSurface.EditorPopover;",
        "topmost is { } surface;")]
    public void TheOpeningLandingRootsRefuseEachPlantedChange(string bypass, string file, string from, string to)
    {
        Assert.Empty(OpeningLandingRootOffenders(ShellUnits(), WindowXamlNames()));

        CompilationUnitSyntax planted = Parse(PlantedText(file, from, to));
        List<Unit> shell = [.. ShellUnits().Select(unit => unit.Name == file ? unit with { Root = planted } : unit)];
        Assert.Contains(shell, unit => ReferenceEquals(unit.Root, planted));
        Assert.True(
            OpeningLandingRootOffenders(shell, WindowXamlNames()).Count > 0,
            $"the census admitted {bypass}");
    }

    /// <summary>A root the window's XAML names nowhere is refused: the census reads the
    /// names, so a renamed overlay cannot leave a stale root admitted.</summary>
    [Fact]
    public void TheOpeningLandingRootsRefuseARootTheWindowDoesNotName()
    {
        HashSet<string> names = WindowXamlNames();
        Assert.True(names.Remove("SettingsOverlay"), "premise: MainWindow.xaml names no SettingsOverlay");

        Assert.Contains(
            OpeningLandingRootOffenders(ShellUnits(), names),
            offender => offender.Contains("SettingsOverlay", StringComparison.Ordinal));
    }

    /// <summary>
    /// Codex round 7: a press the admission took still reaches
    /// <c>Control</c>'s own double-click detection, which listens past
    /// handled and raises a fresh, unhandled double-click on the control.
    /// The seal's gate is one class handler per double-click event, on
    /// <c>Control</c>, past handled, applying the owning shell's admission —
    /// and nothing else in the shell acts on a double-click ahead of it.
    /// </summary>
    [Fact]
    public void TheDoubleClickWpfRebuildsGoesThroughTheAdmission()
    {
        CSharpSource seal = CSharpSource.Load("MainWindow.Seal.cs");
        ConstructorDeclarationSyntax registration = seal.Root.DescendantNodes()
            .OfType<ConstructorDeclarationSyntax>()
            .Single(constructor => constructor.Modifiers.Any(SyntaxKind.StaticKeyword));
        string[] registered = registration.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation => CSharpSource.Normalize(invocation.Expression) == "EventManager.RegisterClassHandler")
            .Select(invocation => string.Join(",", invocation.ArgumentList.Arguments.Select(argument => CSharpSource.Normalize(argument))))
            .ToArray();
        Assert.Equal(
            DoubleClickEvents.Select(routed =>
                $"typeof(Control),{routed},newMouseButtonEventHandler(OnDoubleClickUnderTheSeal),handledEventsToo:true"),
            registered);
        Assert.Equal(
            "if(senderisDependencyObjectelement&&ShellSeal.ShellOf(element)isMainWindowshell){_=shell.SealTakes(e);}",
            CSharpSource.Normalize(Assert.Single(seal.Method("OnDoubleClickUnderTheSeal").Body!.Statements)));

        List<string> offenders = DoubleClickOffenders(ShellUnits());
        Assert.True(
            offenders.Count == 0,
            "double-click routes the seal's class handler does not govern:\n  " + string.Join("\n  ", offenders));
    }

    [Fact]
    public void NothingInTheShellListensPastAHandledInputOrAheadOfTheRoutes()
    {
        List<string> offenders =
        [
            .. PastHandledOffenders(ShellUnits()),
            .. PastHandledSetterOffenders(ShellCompilation.Compilation, ShellXaml()),
            .. InputManagerHookBindingOffenders(ShellCompilation.Compilation),
        ];
        Assert.True(
            offenders.Count == 0,
            "listeners that act on input the seal's admission took, or see it before the window does:\n  "
            + string.Join("\n  ", offenders));
    }

    /// <summary>The detectors catch each bypass they exist for — a census
    /// that cannot fail proves nothing.</summary>
    [Theory]
    [InlineData("xaml-attribute", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" PreviewKeyDown=\"Window_PreviewKeyDown\" KeyUp=\"Bypass\" />")]
    [InlineData("xaml-late-check", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" PreviewKeyDown=\"Window_PreviewKeyDown\" PreviewMouseDown=\"Late\" />")]
    // #2103: the key-up route is admitted by its name only when it calls the admission first.
    [InlineData("xaml-key-up-route-late", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" PreviewKeyDown=\"Window_PreviewKeyDown\" KeyUp=\"Window_KeyUp\" />")]
    [InlineData("code-subscription", "class MainWindow { void M() { PreviewKeyDown += Bypass; } }")]
    [InlineData("code-add-handler", "class MainWindow { void M() { AddHandler(Keyboard.KeyDownEvent, new KeyEventHandler(Bypass)); } }")]
    [InlineData("code-lambda", "class MainWindow { void M() { AddHandler(Mouse.MouseUpEvent, new MouseButtonEventHandler((s, e) => { })); } }")]
    // #2103's red team, H1: the Alt+numpad record is admitted in its pinned body only, and
    // not once it also marks the composition handled.
    [InlineData("code-record-marks-handled", "partial class MainWindow { void M() { AddHandler(TextCompositionManager.PreviewTextInputStartEvent, new TextCompositionEventHandler(Window_AltNumpadEntryCounted)); } private void Window_AltNumpadEntryCounted(object sender, TextCompositionEventArgs e) { if (e.TextComposition.GetType() == typeof(TextComposition) && e.TextComposition.AutoComplete == TextCompositionAutoComplete.Off && (Keyboard.Modifiers & ModifierKeys.Alt) != 0) { _altNumpadEntry = true; } e.Handled = true; } }")]
    [InlineData("second-seal-read", "class MainWindow { bool M() => _viewModel.Palette.IsSealed; }")]
    [InlineData("past-handled", "class Other { void M(UIElement u) { u.AddHandler(Keyboard.KeyDownEvent, new KeyEventHandler(X), true); } }")]
    [InlineData("class-handler", "class Other { static void M() { EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent, new KeyEventHandler(X)); } }")]
    [InlineData("focus-class-handler-elsewhere", "class Other { static void M() { EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(X), true); } }")]
    [InlineData("input-manager", "class Other { void M() { InputManager.Current.PreProcessInput += X; } }")]
    // #2096: the one reviewed input-manager hook admits only itself, in its own file, with its
    // reviewed body: the same hook elsewhere, another hook in its file, or its handler changed
    // to act on input is still refused.
    [InlineData("input-manager-allowed-elsewhere", "class Other { void M() { InputManager.Current.PreProcessInput += ReadBeforeAPress; } }")]
    [InlineData("input-manager-hook-part", "        Holds.Remove(route);|=>|        Holds.Remove(route);\n        InputManager.Current.PostProcessInput += (_, _) => { };")]
    [InlineData("input-manager-allowed-shadowed", "            PreProcessInputEventHandler ReadBeforeAPress = (_, e) => e.Cancel();\n            InputManager.Current.PreProcessInput += ReadBeforeAPress;")]
    [InlineData("input-manager-allowed-twice", "            InputManager.Current.PreProcessInput += ReadBeforeAPress;\n            InputManager.Current.PreProcessInput += ReadBeforeAPress;")]
    [InlineData("input-manager-read-replaced", "class Other { void M() { RestingPointerHold.MouseForTests = null!; } }")]
    [InlineData("input-manager-read-changed", "        public void Synchronize() { }")]
    // Codex round 1: the read's getter, its guard and the WPF it names are pinned too, so the
    // hook can't gain an effect, a second registration or a shadowing Mouse through them.
    [InlineData("input-manager-hook-part", "        get => t_mouseForTests ?? WpfMouse.Instance;|=>|        get { if (t_mouseForTests is null) { Keyboard.ClearFocus(); } return t_mouseForTests ?? WpfMouse.Instance; }")]
    [InlineData("input-manager-hook-part", "        if (!t_readsBeforeAPress)|=>|        if (true)")]
    // Codex round 2: the hook's state is named nowhere else, and its parts' names bind only to
    // what was reviewed, so a tuple target, a ref alias, a shadowing local or an alias for
    // ThreadStatic can't stand in.
    [InlineData("input-manager-read-replaced", "class Other { void M(RestingPointerHold.IHeldMouse replacement) { (RestingPointerHold.MouseForTests, _) = (replacement, 0); } }")]
    [InlineData("input-manager-hook-part", "        Holds.Remove(route);|=>|        Holds.Remove(route);\n        ref IHeldMouse? slot = ref t_mouseForTests;\n        slot = null;")]
    [InlineData("input-manager-hook-part", "        Holds.Remove(route);|=>|        Holds.Remove(route);\n        (t_readsBeforeAPress, _) = (false, 0);")]
    [InlineData("input-manager-hook-part", "        if (!t_readsBeforeAPress)|=>|        bool t_readsBeforeAPress = false;\n        if (!t_readsBeforeAPress)")]
    [InlineData("input-manager-hook-part", "using System.Windows.Input;|=>|using System.Windows.Input;\nusing ThreadStaticAttribute = System.NonSerializedAttribute;")]
    [InlineData("input-manager-hook-part", "        Holds.Remove(route);|=>|        Holds.Remove(route);\n        t_readsBeforeAPress = false;")]
    [InlineData("input-manager-hook-part", "    private sealed class WpfMouse : IHeldMouse|=>|    private static class Mouse\n    {\n        internal static readonly RoutedEvent PreviewMouseDownEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent;\n\n        internal static void Synchronize() => Keyboard.ClearFocus();\n    }\n\n    private sealed class WpfMouse : IHeldMouse")]
    [InlineData("input-manager-hook-part", "                MouseForTests.Synchronize();|=>|                MouseForTests.Synchronize();\n                e.Cancel();")]
    [InlineData("double-click-class-handler", "class Other { static Other() { EventManager.RegisterClassHandler(typeof(ListBox), Control.MouseDoubleClickEvent, new MouseButtonEventHandler(X), true); } }")]
    [InlineData("double-click-override", "class Other : ListBox { protected override void OnMouseDoubleClick(MouseButtonEventArgs e) => Run(); }")]
    [InlineData("click-count-read", "class Other { void Pressed(object s, MouseButtonEventArgs e) { if (e.ClickCount == 2) Run(); } }")]
    [InlineData("reviewed-bubble-past-handled", "class SelectorFocus { static void M() { EventManager.RegisterClassHandler(typeof(ListBox), Mouse.MouseDownEvent, new MouseButtonEventHandler(X), handledEventsToo: true); } }")]
    [InlineData("focus-allowance-other-input", "class RegionFocusGuard { static void M() { EventManager.RegisterClassHandler(typeof(Window), Keyboard.PreviewKeyDownEvent, new KeyEventHandler(X), true); } }")]
    // CB-19: SizeChangedEvent is admitted as a layout event, and that admits
    // nothing else: the row tracker's own file, registering an input event the
    // way it registers SizeChanged, is still refused.
    [InlineData("row-tracker-input-key", "class ComboBoxRowPlaces { internal static void Register() { EventManager.RegisterClassHandler(typeof(ComboBox), UIElement.PreviewKeyDownEvent, new KeyEventHandler(X)); } }")]
    [InlineData("row-tracker-input-pointer", "class ComboBoxRowPlaces { internal static void Register() { EventManager.RegisterClassHandler(typeof(ComboBox), Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(X)); } }")]
    [InlineData("transition-side-effect", "        Keyboard.ClearFocus();\n        if (Held is not { } held)")]
    [InlineData("transition-delegate-side-effect", "                    withdraw: () => { Keyboard.ClearFocus(); return surface.CancelFocusLanding(held); },")]
    [InlineData("transition-focus-api", "        held.Detach();\n        FocusManager.SetFocusedElement(held.Target()!, null);")]
    [InlineData("hwnd-hook-reads-keys", "        if (message == WmEnable)\n        {\n            Recompute();\n        }\n\n        if (message == 0x0100)\n        {\n            Recompute();\n        }")]
    [InlineData("hwnd-hook-second", "class Other { void M(HwndSource source) { source.AddHook(Hook); } }")]
    // #2021: the announcement dispatcher's hook reads WM_ACTIVATEAPP and nothing else.
    [InlineData("hwnd-hook-activations-reads-keys", "        if (message == WmActivateApp)\n        {\n            ActivateApp(wParam != IntPtr.Zero, unchecked((uint)lParam.ToInt64()));\n        }\n\n        if (message == 0x0100)\n        {\n            ActivateApp(true, 0);\n        }")]
    [InlineData("input-override-key", "partial class MainWindow { protected override void OnPreviewKeyDown(KeyEventArgs e) { } }")]
    [InlineData("input-override-pointer", "partial class MainWindow { protected override void OnPreviewMouseDown(MouseButtonEventArgs e) { } }")]
    // CB-38: a drag's arguments are no input arguments, so a drop route and a
    // drop override are planted on their own, and so are the touch and stylus
    // hooks that hear input ahead of the window's routes.
    [InlineData("xaml-drop-attribute", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" PreviewKeyDown=\"Window_PreviewKeyDown\" PreviewDrop=\"Bypass\" />")]
    [InlineData("input-override-drop", "partial class MainWindow { protected override void OnPreviewDrop(DragEventArgs e) { } }")]
    // Codex round 2 on CB-38: an override's parameter is judged by its bound
    // type, so an alias hides no drag or touch override.
    [InlineData("input-override-aliased-drop", "using DropArguments = System.Windows.DragEventArgs;\npartial class MainWindow { protected override void OnPreviewDrop(DropArguments e) { } }")]
    [InlineData("input-override-aliased-touch", "using Contact = System.Windows.Input.TouchEventArgs;\npartial class MainWindow { protected override void OnPreviewTouchDown(Contact e) { } }")]
    // A window attribute with a namespace prefix is read through its xmlns.
    [InlineData("xaml-prefixed-drop-attribute", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:dd=\"clr-namespace:System.Windows;assembly=PresentationCore\" PreviewKeyDown=\"Window_PreviewKeyDown\" dd:DragDrop.PreviewDrop=\"Bypass\" />")]
    [InlineData("touch-frame-hook", "class Other { void M() { Touch.FrameReported += X; } }")]
    [InlineData("stylus-plug-in-hook", "class Other : UIElement { void M() { StylusPlugIns.Add(new Plug()); } }")]
    // CB-38: the seal takes no stylus preview, so any stylus handler in the
    // shell, in code or in XAML, would act under it. The code rows are bound
    // through the shell's compilation (codex round 1 on CB-38): a conditional
    // registration, an event held in a local, an event the census cannot
    // resolve under a handler that could take a stylus event, and an
    // EventSetter built in code; in XAML an attribute and a style's
    // EventSetter, plain or owner-qualified.
    [InlineData("stylus-subscription", "class PlantedSubscription { void M(UIElement u) { u.PreviewStylusDown += X; } void X(object sender, StylusDownEventArgs e) { } }")]
    [InlineData("stylus-registration", "class PlantedRegistration { void M(UIElement u) { u.AddHandler(Stylus.StylusSystemGestureEvent, new StylusSystemGestureEventHandler(X)); } void X(object sender, StylusSystemGestureEventArgs e) { } }")]
    [InlineData("stylus-attached-registration", "class PlantedAttached { void M(UIElement u) { Stylus.AddStylusButtonUpHandler(u, X); } void X(object sender, StylusButtonEventArgs e) { } }")]
    [InlineData("stylus-override", "class PlantedOverride : UIElement { protected override void OnStylusSystemGesture(StylusSystemGestureEventArgs e) { } }")]
    [InlineData("stylus-conditional-registration", "class PlantedConditional { void M(UIElement? u) { u?.AddHandler(Stylus.PreviewStylusDownEvent, new StylusDownEventHandler(X)); } void X(object sender, StylusDownEventArgs e) { } }")]
    [InlineData("stylus-event-variable", "class PlantedVariable { void M(UIElement u) { RoutedEvent route = Stylus.PreviewStylusDownEvent; u.AddHandler(route, new RoutedEventHandler(X)); } void X(object sender, RoutedEventArgs e) { } }")]
    [InlineData("stylus-unresolved-event", "class PlantedUnresolved { void M(UIElement u, RoutedEvent route) { u.AddHandler(route, new RoutedEventHandler(X)); } void X(object sender, RoutedEventArgs e) { } }")]
    [InlineData("stylus-code-setter", "class PlantedSetter { Style M() { var style = new Style(typeof(Border)); style.Setters.Add(new EventSetter(UIElement.PreviewStylusDownEvent, new StylusDownEventHandler(X))); return style; } void X(object sender, StylusDownEventArgs e) { } }")]
    [InlineData("stylus-xaml", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Border StylusUp=\"X\" /></Window>")]
    [InlineData("stylus-xaml-setter", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Window.Resources><Style TargetType=\"Border\"><EventSetter Event=\"PreviewStylusDown\" Handler=\"X\" /></Style></Window.Resources></Window>")]
    // Codex round 2 on CB-38: a field the census follows only when nothing
    // else ever writes it; a method group of a registration API; a XAML
    // attribute with a namespace prefix.
    [InlineData("stylus-mutable-field", "class PlantedMutableField { static RoutedEvent route = Keyboard.KeyDownEvent; void M(UIElement u) { route = Stylus.StylusUpEvent; u.AddHandler(route, new RoutedEventHandler(X)); } void X(object sender, RoutedEventArgs e) { } }")]
    [InlineData("stylus-readonly-field-set-in-constructor", "class PlantedConstructedField { readonly RoutedEvent route = Keyboard.KeyDownEvent; PlantedConstructedField() { route = Stylus.StylusUpEvent; } void M(UIElement u) { u.AddHandler(route, new RoutedEventHandler(X)); } void X(object sender, RoutedEventArgs e) { } }")]
    [InlineData("stylus-method-group", "class PlantedMethodGroup { void M(UIElement u) { Action<DependencyObject, StylusEventHandler> add = Stylus.AddStylusUpHandler; add(u, X); } void X(object sender, StylusEventArgs e) { } }")]
    [InlineData("stylus-static-import-method-group", "using static System.Windows.Input.Stylus;\nclass PlantedImportedGroup { void M(UIElement u) { Action<DependencyObject, StylusDownEventHandler> add = AddPreviewStylusDownHandler; add(u, X); } void X(object sender, StylusDownEventArgs e) { } }")]
    [InlineData("registration-method-group", "class PlantedAddHandlerGroup { Action<RoutedEvent, Delegate> M(UIElement u) => u.AddHandler; }")]
    [InlineData("stylus-xaml-prefixed", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:pen=\"clr-namespace:System.Windows.Input;assembly=PresentationCore\"><Border pen:Stylus.StylusUp=\"X\" /></Window>")]
    [InlineData("stylus-xaml-qualified-setter", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Window.Resources><Style TargetType=\"Border\"><EventSetter Event=\"Stylus.PreviewStylusDown\" Handler=\"X\" /></Style></Window.Resources></Window>")]
    // CB-38: a style's setter runs after the window's admission and sees no
    // input it took, unless it listens past handled; then a touch's and a
    // drop's events act under the seal like any other input.
    [InlineData("past-handled-xaml-setter-touch", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Window.Resources><Style TargetType=\"ListBoxItem\"><EventSetter Event=\"PreviewTouchDown\" Handler=\"X\" HandledEventsToo=\"True\" /></Style></Window.Resources></Window>")]
    [InlineData("past-handled-xaml-setter-drop", "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Window.Resources><Style TargetType=\"ListBoxItem\"><EventSetter Event=\"Drop\" Handler=\"X\" HandledEventsToo=\"True\" /></Style></Window.Resources></Window>")]
    // Codex round 2 on CB-38: an EventSetter written after its construction.
    [InlineData("past-handled-setter-retargeted-touch", "class PlantedRetargetedTouch { Style M() { var setter = new EventSetter(FrameworkElement.LoadedEvent, new RoutedEventHandler(X)) { HandledEventsToo = true }; setter.Event = UIElement.PreviewTouchDownEvent; var style = new Style(typeof(Border)); style.Setters.Add(setter); return style; } void X(object sender, RoutedEventArgs e) { } }")]
    [InlineData("past-handled-setter-retargeted-drop", "class PlantedRetargetedDrop { Style M() { var setter = new EventSetter(FrameworkElement.LoadedEvent, new RoutedEventHandler(X)) { HandledEventsToo = true }; setter.Event = DragDrop.PreviewDropEvent; var style = new Style(typeof(Border)); style.Setters.Add(setter); return style; } void X(object sender, RoutedEventArgs e) { } }")]
    [InlineData("past-handled-code-setter", "class PlantedPastHandledSetter { Style M() { var style = new Style(typeof(ListBoxItem)); style.Setters.Add(new EventSetter(UIElement.TouchDownEvent, new EventHandler<TouchEventArgs>(X)) { HandledEventsToo = true }); return style; } void X(object? sender, TouchEventArgs e) { } }")]
    [InlineData("owned-window-route-missing", "        owned.PreviewMouseWheel += Take;\n")]
    [InlineData("owned-window-unadmitted", "internal static class Planted { internal static void Open(Window owner) { var window = new Window { Owner = owner }; window.Show(); } }")]
    [InlineData("owned-window-admitted-late", "internal static class Planted { internal static void Open(Window owner) { var window = new Window { Owner = owner }; window.PreviewKeyDown += (_, _) => { }; ShellSeal.Admit(window); window.Show(); } }")]
    [InlineData("owned-window-conditional-show", "internal static class Planted { internal static void Open(Window owner) { Window? window = new Window { Owner = owner }; window?.Show(); } }")]
    [InlineData("owned-window-shown-elsewhere", "internal static class Planted { static Window Build(Window owner) { var window = new Window { Owner = owner }; ShellSeal.Admit(window); return window; } internal static void Open(Window owner) => Build(owner).Show(); }")]
    [InlineData("owned-window-show-method-group", "internal static class Planted { internal static void Open(Window owner) { var window = new Window { Owner = owner }; window.Dispatcher.BeginInvoke(new System.Action(window.Show)); } }")]
    [InlineData("modal-dialog-admitted", "internal static class Planted { internal static void Ask(Window owner) { var dialog = new Window(); dialog.Owner = owner; ShellSeal.Admit(dialog); _ = dialog.ShowDialog(); } }")]
    [InlineData("shell-of-follows-owner", "    internal static MainWindow? ShellOf(DependencyObject element)\n    {\n        for (Window? window = Window.GetWindow(element); window is not null; window = window.Owner)\n        {\n            if (window is MainWindow shell)\n            {\n                return shell;\n            }\n        }\n\n        return null;\n    }\n\n    internal static MainWindow? Unused(DependencyObject element) => Window.GetWindow(element) switch")]
    public void EachDetectorCatchesItsBypass(string bypass, string source)
    {
        // The WB-15 rows plant into a real file — through the compilation
        // where the detector binds — and the real files are clean.
        List<string>? planted = bypass switch
        {
            "transition-side-effect" => TransitionCallGraphOffenders(
                PlantInto(FocusObserverFile, "        if (Held is not { } held)", source)),
            "transition-delegate-side-effect" => TransitionCallGraphOffenders(
                PlantInto("MainWindow.xaml.cs", "                    withdraw: () => surface.CancelFocusLanding(held),", source)),
            "transition-focus-api" => TransitionCallGraphOffenders(
                PlantInto(FocusObserverFile, "        held.Detach();", source)),
            "hwnd-hook-reads-keys" => HwndHookOffenders(ShellUnits().Select(unit => unit.Name == MonitorFile
                ? new Unit(unit.Name, Parse(PlantedText(MonitorFile, "        if (message == WmEnable)\n        {\n            Recompute();\n        }", source)))
                : unit)),
            "hwnd-hook-second" => HwndHookOffenders(ShellUnits().Append(new Unit("Other.cs", Parse(source)))),
            "hwnd-hook-activations-reads-keys" => HwndHookOffenders(ShellUnits().Select(unit => unit.Name == DispatcherFile
                ? new Unit(unit.Name, Parse(PlantedText(DispatcherFile, "        if (message == WmActivateApp)\n        {\n            ActivateApp(wParam != IntPtr.Zero, unchecked((uint)lParam.ToInt64()));\n        }", source)))
                : unit)),
            "input-override-key" or "input-override-pointer" or "input-override-drop" or "input-override-aliased-drop" or "input-override-aliased-touch" =>
                PlantedOnly(WithPlanted(source), static (planted, trees) => InputOverrideOffenders(planted, trees)),
            "owned-window-route-missing" => OwnedWindowOffenders(PlantInto(OwnedWindowGuardFile, source, string.Empty)),
            "owned-window-unadmitted" or "owned-window-admitted-late" or "modal-dialog-admitted"
                or "owned-window-conditional-show" or "owned-window-shown-elsewhere" or "owned-window-show-method-group" =>
                OwnedWindowOffenders(ShellCompilation.Compilation.AddSyntaxTrees(
                    CSharpSyntaxTree.ParseText(
                        "using System.Windows;\nnamespace SlateWindows;\n" + source,
                        (CSharpParseOptions)ShellCompilation.Compilation.SyntaxTrees.First().Options,
                        path: "Planted.cs"))),
            "stylus-subscription" or "stylus-registration" or "stylus-attached-registration" or "stylus-override"
                or "stylus-conditional-registration" or "stylus-event-variable" or "stylus-unresolved-event" or "stylus-code-setter"
                or "stylus-mutable-field" or "stylus-readonly-field-set-in-constructor" or "stylus-method-group"
                or "stylus-static-import-method-group" or "registration-method-group" =>
                PlantedOnly(WithPlanted(source), static (planted, trees) => StylusOffenders(planted, [], trees)),
            "stylus-xaml" or "stylus-xaml-setter" or "stylus-xaml-qualified-setter" or "stylus-xaml-prefixed" =>
                PlantedOnly(StylusOffenders(NoShellCode, [("Planted.xaml", XElement.Parse(source))])),
            "past-handled-code-setter" or "past-handled-setter-retargeted-touch" or "past-handled-setter-retargeted-drop" =>
                PlantedOnly(WithPlanted(source), static (planted, trees) => PastHandledSetterOffenders(planted, [], trees)),
            "past-handled-xaml-setter-touch" or "past-handled-xaml-setter-drop" =>
                PlantedOnly(PastHandledSetterOffenders(NoShellCode, [("Planted.xaml", XElement.Parse(source))])),
            "input-manager-allowed-shadowed" or "input-manager-allowed-twice" => InputManagerHookBindingOffenders(
                PlantInto(InputManagerHookFile, "            InputManager.Current.PreProcessInput += ReadBeforeAPress;", source)),
            "input-manager-read-replaced" => PlantedOnly(InputManagerHookBindingOffenders(WithPlanted(source))),
            "input-manager-hook-part" => PlantedHookPart(source),
            "input-manager-read-changed" => PastHandledOffenders([new Unit(InputManagerHookFile, Parse(PlantedText(
                InputManagerHookFile, "        public void Synchronize() => Mouse.Synchronize();", source)))]),
            "shell-of-follows-owner" => OwnedWindowOffenders(PlantInto(
                OwnedWindowGuardFile,
                "    internal static MainWindow? ShellOf(DependencyObject element) => Window.GetWindow(element) switch",
                source)),
            _ => null,
        };
        if (planted is not null)
        {
            Assert.True(planted.Count > 0, $"the census missed a planted {bypass} bypass");
            return;
        }


        const string Handlers = """
            partial class MainWindow
            {
                private bool SealTakes(RoutedEventArgs input) => _viewModel.Palette.IsSealed;
                private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
                {
                    if (SealTakes(e))
                    {
                        return;
                    }
                }
                private void Bypass(object sender, KeyEventArgs e) { }
                private void Late(object sender, MouseButtonEventArgs e)
                {
                    Route();
                    _ = SealTakes(e);
                }
                private void Window_KeyUp(object sender, KeyEventArgs e)
                {
                    e.Handled = true;
                    if (SealTakes(e))
                    {
                        return;
                    }
                }
            }
            """;
        var handlers = new Unit("MainWindow.Seal.cs", Parse(Handlers));
        List<string> found = bypass switch
        {
            "xaml-attribute" or "xaml-late-check" or "xaml-key-up-route-late" or "xaml-drop-attribute" or "xaml-prefixed-drop-attribute" =>
                WindowRouteOffenders(XElement.Parse(source), [handlers]).Offenders,
            "code-subscription" or "code-add-handler" or "code-lambda" or "code-record-marks-handled" =>
                WindowRouteOffenders(
                    XElement.Parse("<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" />"),
                    [handlers, new Unit("MainWindow.Extra.cs", Parse(source))]).Offenders,
            "second-seal-read" => SealReaderOffenders([handlers, new Unit("MainWindow.Extra.cs", Parse(source))]),
            "double-click-override" or "click-count-read" => DoubleClickOffenders([new Unit("Other.cs", Parse(source))]),
            "reviewed-bubble-past-handled" => PastHandledOffenders([new Unit("SelectorFocus.cs", Parse(source))]),
            "focus-allowance-other-input" => PastHandledOffenders([new Unit("RegionFocusGuard.cs", Parse(source))]),
            "row-tracker-input-key" or "row-tracker-input-pointer" =>
                PastHandledOffenders([new Unit("ComboBoxRowPlaces.cs", Parse(source))]),
            _ => PastHandledOffenders([new Unit("Other.cs", Parse(source))]),
        };
        Assert.True(found.Count > 0, $"the census missed a planted {bypass} bypass");

        // And the planted handlers alone are clean, so the finding above is
        // the bypass, not the scaffold.
        Assert.Empty(SealReaderOffenders([handlers]));
    }

    /// <summary>
    /// The focus guard is admitted only in its exact shape (PR 4b codex round
    /// 2, F7): <see cref="ClassHandlerAllowed"/> names its events, and
    /// <see cref="FocusGuardShapeOffenders"/> holds its file to exactly the
    /// intended registrations and recording callbacks. The real file is clean,
    /// and each change planted in that same file is an offender.
    /// </summary>
    [Theory]
    [InlineData("a wrong callback",
        "new KeyboardFocusChangedEventHandler(Asked)",
        "new KeyboardFocusChangedEventHandler(Recorded)")]
    [InlineData("a wrong owner",
        "typeof(UIElement), Keyboard.PreviewLostKeyboardFocusEvent",
        "typeof(FrameworkElement), Keyboard.PreviewLostKeyboardFocusEvent")]
    [InlineData("a duplicate registration",
        "new KeyboardFocusChangedEventHandler(Guarded));",
        "new KeyboardFocusChangedEventHandler(Guarded));\n"
        + "        EventManager.RegisterClassHandler(\n"
        + "            typeof(Window), Keyboard.PreviewGotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(Guarded));")]
    [InlineData("the landing past handled",
        "new KeyboardFocusChangedEventHandler(Guarded));",
        "new KeyboardFocusChangedEventHandler(Guarded), handledEventsToo: true);")]
    [InlineData("the record not past handled",
        "new KeyboardFocusChangedEventHandler(Recorded), handledEventsToo: true);",
        "new KeyboardFocusChangedEventHandler(Recorded), handledEventsToo: false);")]
    [InlineData("a registration outside Register()",
        "    internal static UIElement[] ScopesOf(DependencyObject element)",
        "    internal static void Again() => EventManager.RegisterClassHandler(\n"
        + "        typeof(Window), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(Recorded), handledEventsToo: true);\n\n"
        + "    internal static UIElement[] ScopesOf(DependencyObject element)")]
    [InlineData("a lambda handler added",
        "new KeyboardFocusChangedEventHandler(Asked), handledEventsToo: true);",
        "new KeyboardFocusChangedEventHandler(Asked), handledEventsToo: true);\n"
        + "        EventManager.RegisterClassHandler(\n"
        + "            typeof(Window), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) => e.Handled = true), handledEventsToo: true);")]
    [InlineData("a side effect in the record",
        "ScopesAtFocus.AddOrUpdate(input, ScopesOf(focused));",
        "ScopesAtFocus.AddOrUpdate(input, ScopesOf(focused));\n            Keyboard.ClearFocus();")]
    [InlineData("a side effect in the request's note",
        "_directRequest = (new WeakReference<IInputElement>(old), new WeakReference<IInputElement>(requested));",
        "_directRequest = (new WeakReference<IInputElement>(old), new WeakReference<IInputElement>(requested));\n            e.Handled = true;")]
    public void TheFocusGuardIsAdmittedOnlyInItsExactShape(string bypass, string from, string to)
    {
        string real = File.ReadAllText(Path.Combine(SourceText.ShellSourceRoot(), FocusGuardFile));
        Assert.Empty(FocusGuardShapeOffenders(new Unit(FocusGuardFile, Parse(real))));
        Assert.Empty(PastHandledOffenders([new Unit(FocusGuardFile, Parse(real))]));
        Assert.True(
            real.Split(from).Length == 2,
            $"the planted {bypass} no longer finds its one anchor in {FocusGuardFile} — update the row");

        List<string> found = PastHandledOffenders([new Unit(FocusGuardFile, Parse(real.Replace(from, to, StringComparison.Ordinal)))]);
        Assert.True(found.Count > 0, $"the census admitted {bypass} in the focus guard's own file");
    }

    /// <summary>
    /// The departure observer is admitted only in its exact shape (codex on
    /// PR 8's merge with #1298): <see cref="ClassHandlerAllowed"/> names its
    /// events, and <see cref="FocusObserverShapeOffenders"/> holds its file to
    /// exactly the intended registrations. The real file is clean — two
    /// registrations in one loop over three owners, six at run time — and
    /// each change planted in that same file is an offender.
    /// </summary>
    [Theory]
    [InlineData("a wrong callback",
        "Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus)",
        "Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnLostKeyboardFocus)")]
    [InlineData("a wrong owner", "typeof(ContentElement)", "typeof(Control)")]
    [InlineData("an owner more", "typeof(UIElement3D) }", "typeof(UIElement3D), typeof(Window) }")]
    [InlineData("a duplicate registration",
        "new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus), handledEventsToo: true);",
        "new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus), handledEventsToo: true);\n"
        + "            EventManager.RegisterClassHandler(\n"
        + "                owner, Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus), handledEventsToo: true);")]
    [InlineData("not past handled",
        "new KeyboardFocusChangedEventHandler(OnLostKeyboardFocus), handledEventsToo: true);",
        "new KeyboardFocusChangedEventHandler(OnLostKeyboardFocus), handledEventsToo: false);")]
    [InlineData("a side-effecting handler added",
        "new KeyboardFocusChangedEventHandler(OnLostKeyboardFocus), handledEventsToo: true);",
        "new KeyboardFocusChangedEventHandler(OnLostKeyboardFocus), handledEventsToo: true);\n"
        + "            EventManager.RegisterClassHandler(\n"
        + "                owner, Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) => e.Handled = true), handledEventsToo: true);")]
    [InlineData("a registration outside the loop",
        "    public void Dispose()",
        "    internal static void Again() => EventManager.RegisterClassHandler(\n"
        + "        typeof(UIElement), Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus), handledEventsToo: true);\n\n"
        + "    public void Dispose()")]
    [InlineData("a side-effecting handler substituted",
        "Transition(e.OldFocus, e.NewFocus);",
        "Transition(e.OldFocus, e.NewFocus);\n                Keyboard.ClearFocus();")]
    public void TheFocusObserverIsAdmittedOnlyInItsExactShape(string bypass, string from, string to)
    {
        string real = File.ReadAllText(Path.Combine(SourceText.ShellSourceRoot(), FocusObserverFile));
        Assert.Empty(FocusObserverShapeOffenders(new Unit(FocusObserverFile, Parse(real))));
        Assert.Empty(PastHandledOffenders([new Unit(FocusObserverFile, Parse(real))]));
        Assert.True(
            real.Split(from).Length == 2,
            $"the planted {bypass} no longer finds its one anchor in {FocusObserverFile} — update the row");

        List<string> found = PastHandledOffenders([new Unit(FocusObserverFile, Parse(real.Replace(from, to, StringComparison.Ordinal)))]);
        Assert.True(found.Count > 0, $"the census admitted {bypass} in the departure observer's own file");
    }

    /// <summary>
    /// WB-15 (#1313): OD-12's premise is that a focus transition "only
    /// withdraws or notes the held landing". The callbacks are pinned whole,
    /// so a side effect would hide in what they call: the observer's
    /// <c>Transition</c> and each slot's <c>OnTransition</c> are pinned too,
    /// <c>OnTransition</c> calls only its reviewed callees, and nothing two
    /// calls deep from it moves the keys, runs a command or speaks.
    /// </summary>
    [Fact]
    public void TheFocusObserversTransitionCallGraphHasNoSideEffects()
    {
        string real = File.ReadAllText(Path.Combine(SourceText.ShellSourceRoot(), FocusObserverFile));
        Assert.Empty(FocusObserverShapeOffenders(new Unit(FocusObserverFile, Parse(real))));
        List<string> offenders = TransitionCallGraphOffenders(ShellCompilation.Compilation);
        Assert.True(
            offenders.Count == 0,
            "the departure observer's transition does more than withdraw or note the held landing (OD-12):\n  "
            + string.Join("\n  ", offenders));
    }

    /// <summary>
    /// Plan 47 CB-38b (the diff red team's F5): the observer tells each slot's window the
    /// keys moved, and what hears it is judged too. One subscription in the shell, the
    /// window's modal presentation (<see cref="KeysMovedSubscription"/> in
    /// <see cref="KeysMovedSubscriberFile"/>); its direct callees, and those of the
    /// recompute it hands the state to, are <see cref="PresentationCallees"/>; and nothing
    /// it reaches <see cref="PresentationWalkDepth"/> calls deep, the hosts' own walk
    /// included, moves the keys, runs a command or speaks. It reads where the keys are,
    /// which no transition rule refuses. The hosts' PresenceChanged has one subscriber
    /// too, the window's handler (<see cref="PresenceSubscription"/>), judged the same way.
    /// The walk follows a raise of a static event to its
    /// handlers (the canvas overlay's popup gates), reads each callee from its shortest
    /// route, and reports what its depth stops and a handler it cannot trace (#1955).
    /// It does not see a raise of an instance event, a raise through a local copy of
    /// the delegate, or a call through an interface or a virtual to an override it
    /// does not resolve.
    /// </summary>
    [Fact]
    public void OnlyTheWindowsPresentationHearsTheKeysMoveAndItMovesNothing()
    {
        List<string> offenders = KeysMovedOffenders(ShellCompilation.Compilation);
        Assert.True(
            offenders.Count == 0,
            "what hears the departure observer's KeysMoved does more than present the window's modal state:\n  "
            + string.Join("\n  ", offenders));
    }

    /// <summary>The KeysMoved census catches each bypass it exists for, planted through the
    /// compilation where it binds: a second subscriber, a callee outside the presentation's
    /// list, a focus move three calls deep in what the presentation reads, a focus move in
    /// the hosts' walk (PopoverHolding) and at the deepest point of the away rule it
    /// reads (TheKeysAreAway's WindowOf), a focus move in a setter the presentation
    /// writes, the same in a setter a tuple deconstruction writes (a position the
    /// accessor classifier cannot prove a plain read, so it follows both accessors),
    /// the same in a setter a compound assignment, an
    /// increment or a ??= writes and in an expression-bodied getter the walk reads
    /// (#1955 comment 7260624608, G3), a second subscriber to the hosts'
    /// PresenceChanged, and a focus move in a handler of the canvas overlay's static
    /// event, which the presentation raises, subscribed directly or handed to a popup
    /// gate (#1955 comment 7258782228), and a handler of that event a factory
    /// returns, which the walk refuses rather than read the factory as the handler. The
    /// away rule's plant is read from both subscribers; the presence handler reads WindowOf
    /// at 9, inside <see cref="PresentationWalkDepth"/> (G3).</summary>
    [Theory]
    [InlineData("a second subscriber")]
    [InlineData("a callee outside the list")]
    [InlineData("a focus move three calls deep")]
    [InlineData("a focus move in the host's walk")]
    [InlineData("a focus move in the walk's away rule")]
    [InlineData("a focus move in a setter the presentation writes")]
    [InlineData("a focus move in a setter a tuple deconstruction writes")]
    [InlineData("a focus move in a setter a compound assignment writes")]
    [InlineData("a focus move in a setter an increment writes")]
    [InlineData("a focus move in a setter a ??= writes")]
    [InlineData("a focus move in an expression-bodied getter")]
    [InlineData("a second presence subscriber")]
    [InlineData("a focus move in a handler of the canvas overlay event")]
    [InlineData("a focus move in a handler a popup gate subscribes")]
    [InlineData("a handler of the canvas overlay event a factory returns")]
    public void TheKeysMovedCensusCatchesItsBypass(string bypass)
    {
        const string compound = "internal static class PlantedCompound { internal static int Count { get => 0; set => Keyboard.ClearFocus(); } "
            + "internal static string? Text { get => null; set => Keyboard.ClearFocus(); } internal static IInputElement Focused => Keyboard.Focus(null!); }";
        const string away = "        if (TheKeysAreAway(keys, window))\n";
        CSharpCompilation planted = bypass switch
        {
            "a focus move in a setter a compound assignment writes" => WithPlanted(
                compound, PlantInto("EditorInteractionPopoverHost.cs", away, "        PlantedCompound.Count += 1;\n" + away)),
            "a focus move in a setter an increment writes" => WithPlanted(
                compound, PlantInto("EditorInteractionPopoverHost.cs", away, "        PlantedCompound.Count++;\n" + away)),
            "a focus move in a setter a ??= writes" => WithPlanted(
                compound, PlantInto("EditorInteractionPopoverHost.cs", away, "        PlantedCompound.Text ??= \"\";\n" + away)),
            "a focus move in an expression-bodied getter" => WithPlanted(
                compound, PlantInto("EditorInteractionPopoverHost.cs", away, "        _ = PlantedCompound.Focused;\n" + away)),
            "a focus move in a handler of the canvas overlay event" => WithPlanted(
                "internal sealed class PlantedOverlay { internal void Listen() => Canvas.CanvasSurfaceView.ShellOverlayChanged += Moves; private void Moves() => Keyboard.ClearFocus(); }"),
            "a focus move in a handler a popup gate subscribes" => WithPlanted(
                "internal sealed class PlantedGate { internal PlantedGate(FrameworkElement owner) => _ = new ShellPopupGate(owner, Moved); private static void Moved() => Keyboard.ClearFocus(); }"),
            "a handler of the canvas overlay event a factory returns" => WithPlanted(
                "internal sealed class PlantedFactory { internal void Listen() => Canvas.CanvasSurfaceView.ShellOverlayChanged += Build(); "
                + "private static System.Action Build() => Moves; private static void Moves() => Keyboard.ClearFocus(); }"),
            "a second subscriber" => WithPlanted(
                "internal sealed class PlantedListener { internal void Listen(EditorLandingSlot slot) => slot.KeysMoved += Heard; private void Heard() { } }"),
            "a focus move in the host's walk" => PlantInto(
                "EditorInteractionPopoverHost.cs",
                "        if (TheKeysAreAway(keys, window))\n",
                "        Keyboard.ClearFocus();\n        if (TheKeysAreAway(keys, window))\n"),
            "a focus move in a setter the presentation writes" => PlantInto(
                KeysMovedSubscriberFile,
                "        private set => SetValue(IsEditorPopoverModalProperty, value);\n",
                "        private set { Keyboard.ClearFocus(); SetValue(IsEditorPopoverModalProperty, value); }\n"),
            "a focus move in the walk's away rule" => PlantInto(
                "EditorInteractionPopoverHost.cs",
                "        DependencyObject? at = keys;\n",
                "        Keyboard.ClearFocus();\n        DependencyObject? at = keys;\n"),
            "a focus move in a setter a tuple deconstruction writes" => WithPlanted(
                "internal static class PlantedWrite { internal static bool PlantedSetterMovesTheKeys { get => false; set => Keyboard.ClearFocus(); } }",
                PlantInto(
                    "EditorInteractionPopoverHost.cs",
                    "        if (TheKeysAreAway(keys, window))\n",
                    "        (PlantedWrite.PlantedSetterMovesTheKeys, _) = (true, 0);\n        if (TheKeysAreAway(keys, window))\n")),
            "a second presence subscriber" => WithPlanted(
                "internal sealed class PlantedPresence { internal void Listen() => EditorInteractionPopoverHost.PresenceChanged += Heard; private void Heard(object? sender, System.EventArgs e) { } }"),
            "a callee outside the list" => PlantInto(
                KeysMovedSubscriberFile,
                "        IsEditorPopoverModal = topmost == ModalSurface.EditorPopover;\n",
                "        IsEditorPopoverModal = topmost == ModalSurface.EditorPopover;\n        FocusActiveEditorPane();\n"),
            _ => PlantInto(
                KeysMovedSubscriberFile,
                "    private bool KeysAreInAnOpenEditorPopover() =>\n        EditorInteractionPopoverHost.KeysAreInAnOpenPopover(Keyboard.FocusedElement as DependencyObject, this);\n",
                "    private bool KeysAreInAnOpenEditorPopover()\n    {\n        Keyboard.ClearFocus();\n        return EditorInteractionPopoverHost.KeysAreInAnOpenPopover(Keyboard.FocusedElement as DependencyObject, this);\n    }\n"),
        };
        List<string> offenders = KeysMovedOffenders(planted);
        Assert.True(offenders.Count > 0, $"the census admitted {bypass} behind KeysMoved");
        (string From, string Reached)[] expected = bypass switch
        {
            "a focus move in the walk's away rule" =>
            [
                ("RecomputeModalPresentation → ", "→ WindowOf reaches Keyboard.ClearFocus"),
                ("EditorPopoverPresence_Changed → ", "→ WindowOf reaches Keyboard.ClearFocus"),
            ],
            "a focus move in a setter a compound assignment writes" or "a focus move in a setter an increment writes" => [("", "→ Count reaches Keyboard.ClearFocus")],
            "a focus move in a setter a ??= writes" => [("", "→ Text reaches Keyboard.ClearFocus")],
            "a focus move in an expression-bodied getter" => [("", "→ Focused reaches Keyboard.Focus")],
            "a focus move in a handler of the canvas overlay event" => [("", "→ ShellOverlayChanged → Moves reaches Keyboard.ClearFocus")],
            "a focus move in a handler a popup gate subscribes" => [("", "→ ShellOverlayChanged → Moved reaches Keyboard.ClearFocus")],
            "a handler of the canvas overlay event a factory returns" => [("", "raises ShellOverlayChanged to Build() (Planted.cs:")],
            _ => [],
        };
        foreach ((string from, string reached) in expected)
        {
            Assert.True(
                offenders.Any(offender => offender.StartsWith(from, StringComparison.Ordinal) && offender.Contains(reached, StringComparison.Ordinal)),
                $"the census did not read {bypass} where it was planted ({from}{reached}):\n  " + string.Join("\n  ", offenders));
        }
    }

    /// <summary>A use of a property runs its getter for a read and its setter for a
    /// write, and the walk follows only what the use runs: a read on the presentation's
    /// path of a property whose setter moves the keys is admitted, as the window title's
    /// read of a group's ActiveTab is, whose setter activates the tab and speaks. The
    /// planted read binds, and a read beside it of a property whose getter moves the
    /// keys is reported, so the row cannot pass on a read the walk never reaches
    /// (#1955 comment 7260624608, G3).</summary>
    [Fact]
    public void TheKeysMovedCensusAdmitsAReadOfAPropertyWhoseSetterMovesTheKeys()
    {
        const string reads = "        _ = PlantedRead.PlantedSetterMovesTheKeys;\n        _ = PlantedRead.PlantedGetterMovesTheKeys;\n";
        CSharpCompilation planted = WithPlanted(
            "internal static class PlantedRead { internal static bool PlantedSetterMovesTheKeys { get => false; set => Keyboard.ClearFocus(); } "
            + "internal static bool PlantedGetterMovesTheKeys { get { Keyboard.ClearFocus(); return false; } set { } } }",
            PlantInto(
                "EditorInteractionPopoverHost.cs",
                "        if (TheKeysAreAway(keys, window))\n",
                reads + "        if (TheKeysAreAway(keys, window))\n"));
        AssertThePlantBinds(planted, "EditorInteractionPopoverHost.cs", reads);
        List<string> offenders = KeysMovedOffenders(planted);
        Assert.True(
            offenders.Any(offender => offender.Contains("→ PlantedGetterMovesTheKeys reaches Keyboard.ClearFocus", StringComparison.Ordinal)),
            "the census never reached the planted reads:\n  " + string.Join("\n  ", offenders));
        Assert.False(
            offenders.Any(offender => offender.Contains("PlantedSetterMovesTheKeys", StringComparison.Ordinal)),
            "the census reads a property's setter where the presentation only reads the property:\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>#1955 comment 7260624608, G4: a name inside a nameof runs nothing, so the
    /// walk does not read the getter it names. A read beside it of a getter that moves
    /// the keys is reported, so the row cannot pass on a line the walk never
    /// reaches.</summary>
    [Fact]
    public void TheKeysMovedCensusReadsNoGetterANameofOnlyNames()
    {
        const string names = "        _ = nameof(PlantedName.NamedOnly);\n        _ = PlantedName.ReadToo;\n";
        CSharpCompilation planted = WithPlanted(
            "internal static class PlantedName { internal static IInputElement NamedOnly => Keyboard.Focus(null!); "
            + "internal static IInputElement ReadToo => Keyboard.Focus(null!); }",
            PlantInto("EditorInteractionPopoverHost.cs", "        if (TheKeysAreAway(keys, window))\n", names + "        if (TheKeysAreAway(keys, window))\n"));
        AssertThePlantBinds(planted, "EditorInteractionPopoverHost.cs", names);
        List<string> offenders = KeysMovedOffenders(planted);
        Assert.True(
            offenders.Any(offender => offender.Contains("→ ReadToo reaches Keyboard.Focus", StringComparison.Ordinal)),
            "the census never reached the planted line:\n  " + string.Join("\n  ", offenders));
        Assert.False(
            offenders.Any(offender => offender.Contains("NamedOnly", StringComparison.Ordinal)),
            "the census reads a getter a nameof only names:\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>#1955 comment 7260624608, G2: a callee first reached by a long route and
    /// then by a short one is read again from the short one. Planted in the host's
    /// KeysAreInAnOpenPopover: Shared is reached through Deep and Deeper first, then
    /// directly, and the focus move is two calls past Shared. The report names the short
    /// route only when Shared is read again from it.</summary>
    [Fact]
    public void TheKeysMovedCensusReadsACalleeAgainWhenAShorterRouteReachesIt()
    {
        const string plant = "        PlantedDepth.Deep() && PlantedDepth.Shared() && PopoverHolding(keys, window) is\n";
        CSharpCompilation planted = WithPlanted(
            "internal static class PlantedDepth { internal static bool Deep() => Deeper(); private static bool Deeper() => Shared(); "
            + "internal static bool Shared() => Next(); private static bool Next() => Last(); private static bool Last() { Keyboard.ClearFocus(); return true; } }",
            PlantInto("EditorInteractionPopoverHost.cs", "        PopoverHolding(keys, window) is\n", plant));
        AssertThePlantBinds(planted, "EditorInteractionPopoverHost.cs", plant);
        List<string> offenders = KeysMovedOffenders(planted);
        Assert.True(
            offenders.Any(offender => offender.Contains("→ KeysAreInAnOpenPopover → Shared → Next → Last reaches Keyboard.ClearFocus", StringComparison.Ordinal)),
            "the census did not read Shared again from the shorter route:\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>#1955 comment 7260624608, G2: a method with a body that only a route past
    /// <see cref="PresentationWalkDepth"/> reaches is reported, not skipped in
    /// silence. Planted in the host's KeysAreInAnOpenPopover: a chain of calls one longer
    /// than <see cref="PresentationWalkDepth"/>, generated from it, so a link is past the
    /// depth whatever the depth is.</summary>
    [Fact]
    public void TheKeysMovedCensusReportsACalleePastItsDepth()
    {
        const string plant = "        PlantedCut.C1() && PopoverHolding(keys, window) is\n";
        int links = PresentationWalkDepth + 1;
        string chain = string.Concat(Enumerable.Range(1, links).Select(link =>
            $"internal static bool C{link}() => {(link < links ? $"C{link + 1}()" : "true")}; "));
        CSharpCompilation planted = WithPlanted(
            "internal static class PlantedCut { " + chain + "}",
            PlantInto("EditorInteractionPopoverHost.cs", "        PopoverHolding(keys, window) is\n", plant));
        AssertThePlantBinds(planted, "EditorInteractionPopoverHost.cs", plant);
        List<string> offenders = KeysMovedOffenders(planted);
        Assert.True(
            offenders.Any(offender => offender.StartsWith("RecomputeModalPresentation → ", StringComparison.Ordinal)
                && offender.Contains("→ KeysAreInAnOpenPopover → C1 → ", StringComparison.Ordinal)
                && offender.Contains($" is past PresentationWalkDepth ({PresentationWalkDepth})", StringComparison.Ordinal)),
            "the census stopped at its depth without saying so:\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>A planted line binds: no error in its span of the planted file, so a row
    /// never passes on a line the compiler drops.</summary>
    private static void AssertThePlantBinds(CSharpCompilation compilation, string file, string plant)
    {
        SyntaxTree tree = compilation.SyntaxTrees.Single(candidate => Path.GetFileName(candidate.FilePath) == file);
        int start = tree.GetText().ToString().IndexOf(plant, StringComparison.Ordinal);
        Assert.True(start >= 0, $"the plant is not in {file}");
        Diagnostic[] errors = [.. ShellCompilation.ModelOf(compilation, tree)
            .GetDiagnostics(new Microsoft.CodeAnalysis.Text.TextSpan(start, plant.Length))
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        Assert.True(errors.Length == 0, $"the planted line in {file} does not bind:\n  " + string.Join("\n  ", errors.Select(error => error.ToString())));
    }

    /// <summary>WB-15 (#1313): a raw HWND hook sees every window message
    /// ahead of WPF's input routes. The shell has three: the modal-loop
    /// monitor's, which reads WM_ENABLE and nothing else; since DS-12
    /// (#1813) the title bar's, which reads non-client mouse messages and
    /// nothing else, for Snap Layouts over maximize (a native caption's
    /// clicks never reached the seal either); and since #2021 the
    /// announcement dispatcher's, which reads WM_ACTIVATEAPP and nothing
    /// else, handles none, and only marks when Slate gains focus or loses it
    /// to another process. The name is older than the second and third
    /// hooks; WB-15's verification recipe lists it.</summary>
    [Fact]
    public void TheOnlyHwndHookIsTheModalLoopMonitorsAndItReadsWmEnableOnly()
    {
        List<string> offenders = HwndHookOffenders(ShellUnits());
        Assert.True(offenders.Count == 0, "HWND hooks outside the modal-loop monitor's reviewed one:\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>WB-15 (#1313): an override of a routed input virtual on the
    /// window — <c>OnPreviewKeyDown</c> and its kin — runs as the window's
    /// class handling, ahead of the window's own preview handlers and the
    /// admission. The window's routes are instance handlers by
    /// design.</summary>
    [Fact]
    public void MainWindowOverridesNoRoutedInputVirtual()
    {
        List<string> offenders = InputOverrideOffenders(ShellCompilation.Compilation);
        Assert.True(offenders.Count == 0, "MainWindow overrides a routed input virtual:\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>
    /// Plan 47 CB-38: the seal takes a touch from its own events and a pen
    /// through the press WPF promotes from it, and no stylus preview (a take
    /// of the stylus previews broke the next tap in step 0). So a stylus
    /// handler in the shell, subscribed, registered, overridden or attached
    /// in XAML, would act under the seal; the shell has none.
    /// </summary>
    [Fact]
    public void NothingInTheShellHandlesTheStylus()
    {
        List<string> offenders = StylusOffenders(ShellCompilation.Compilation, ShellXaml());
        Assert.True(
            offenders.Count == 0,
            "stylus handlers in the shell, which act under the seal because it takes no stylus preview:\n  "
            + string.Join("\n  ", offenders));
    }

    /// <summary>
    /// The stylus and setter rules refuse what they cannot prove harmless,
    /// and no more (codex round 1 on CB-38): an event the census cannot
    /// resolve is judged by its handler, so a handler for a key's arguments
    /// passes and one for any routed event's does not; an event that
    /// resolves is judged by its value, whatever handler it is given; and a
    /// setter past handled for an event that carries no input passes.
    /// </summary>
    [Theory]
    [InlineData("unresolved, a key handler", "class PlantedKeys { void M(UIElement u, RoutedEvent route) { u.AddHandler(route, new KeyEventHandler(X)); } void X(object sender, KeyEventArgs e) { } }", false)]
    [InlineData("unresolved, a routed event handler", "class PlantedRouted { void M(UIElement u, RoutedEvent route) { u.AddHandler(route, new RoutedEventHandler(X)); } void X(object sender, RoutedEventArgs e) { } }", true)]
    [InlineData("a key event, a routed event handler", "class PlantedKnown { void M(UIElement u) { u.AddHandler(Keyboard.KeyDownEvent, new RoutedEventHandler(X)); } void X(object sender, RoutedEventArgs e) { } }", false)]
    [InlineData("a key event held in a local", "class PlantedLocal { void M(UIElement u) { RoutedEvent route = Keyboard.KeyDownEvent; u.AddHandler(route, new RoutedEventHandler(X)); } void X(object sender, RoutedEventArgs e) { } }", false)]
    [InlineData("a stylus event in a shell field", "class PlantedField { static readonly RoutedEvent Route = Stylus.StylusUpEvent; void M(UIElement u) { u.AddHandler(Route, new RoutedEventHandler(X)); } void X(object sender, RoutedEventArgs e) { } }", true)]
    [InlineData("a key event or a stylus event", "class PlantedEither { void M(UIElement u, bool pen) { u.AddHandler(pen ? Stylus.StylusUpEvent : Keyboard.KeyUpEvent, new RoutedEventHandler(X)); } void X(object sender, RoutedEventArgs e) { } }", true)]
    public void TheStylusRuleJudgesAnEventByItsValueAndOtherwiseByItsHandler(string form, string source, bool refused)
    {
        List<string> found = PlantedOnly(WithPlanted(source), static (planted, trees) => StylusOffenders(planted, [], trees));
        Assert.True((found.Count > 0) == refused, $"{form}: {(refused ? "not refused" : "refused: " + string.Join("; ", found))}");
    }

    [Fact]
    public void ASetterPastHandledForAnEventThatCarriesNoInputPasses()
    {
        Assert.Empty(PlantedOnly(
            WithPlanted("class PlantedLoaded { Style M() { var style = new Style(typeof(Border)); style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent, new RoutedEventHandler(X)) { HandledEventsToo = true }); return style; } void X(object sender, RoutedEventArgs e) { } }"),
            static (planted, trees) => PastHandledSetterOffenders(planted, [], trees)));
        Assert.Empty(PlantedOnly(PastHandledSetterOffenders(
            NoShellCode,
            [("Planted.xaml", XElement.Parse("<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Window.Resources><Style TargetType=\"Border\"><EventSetter Event=\"Loaded\" Handler=\"X\" HandledEventsToo=\"True\" /></Style></Window.Resources></Window>"))])));
    }

    /// <summary>
    /// #2180: WPF reads what lies under a still pointer again on a capture change, on an
    /// activation and, while a resting-pointer hold lasts, before a press (#2096), and the read
    /// raises a move, an enter or a leave and a cursor query on what it finds, ahead of the
    /// window's admission. So no mouse move, enter, leave or cursor-query handler in the shell,
    /// nor a handler of a mouse's or a stylus's capture gained or lost
    /// (<see cref="PointerCaptureEvents"/>), nor a handler of a change of what a pointer is
    /// directly over or of what holds it (<see cref="PointerChangeEvents"/>),
    /// in code or in XAML, nor what it calls (<see cref="PointerHandlerWalkDepth"/>), moves the
    /// keys, runs a command or speaks: a focus jump there lands before a still pointer's press
    /// is handled, and a screen reader says it. The census must find each form the shell uses:
    /// a subscription with a method group, an override and a subscription with a lambda, and
    /// the reading surface's capture loss override. That override ends a press and queues a
    /// caret move inside the surface; a caret move is no focus move, so it passes.
    /// </summary>
    [Fact]
    public void NoPointerHandlerMovesTheKeysRunsACommandOrSpeaks()
    {
        (List<string> offenders, List<string> listed) = PointerHandlerOffenders(ShellCompilation.Compilation, ShellXaml());
        Assert.True(
            listed.Any(handler => handler.StartsWith("RestingPointerHold.cs:", StringComparison.Ordinal) && handler.EndsWith(" PreviewMouseMove", StringComparison.Ordinal))
                && listed.Any(handler => handler.StartsWith("SlateTextEditor.cs:", StringComparison.Ordinal) && handler.EndsWith(" OnMouseMove", StringComparison.Ordinal))
                && listed.Any(handler => handler.StartsWith("EditorInteractionPopoverHost.cs:", StringComparison.Ordinal) && handler.EndsWith(" MouseEnter", StringComparison.Ordinal)),
            "the census no longer finds the hold's move, the editor's move override or the popover's enter, so its discovery is broken; it found:\n  "
            + string.Join("\n  ", listed));
        Assert.True(
            listed.Any(handler => handler.StartsWith("ReadingSurface.cs:", StringComparison.Ordinal) && handler.EndsWith(" OnLostMouseCapture", StringComparison.Ordinal)),
            "the census no longer finds the reading surface's capture loss override, so its capture arm is broken; it found:\n  "
            + string.Join("\n  ", listed));
        Assert.True(
            offenders.Count == 0,
            "pointer handlers that move the keys, run a command or speak ahead of the seal's admission:\n  "
            + string.Join("\n  ", offenders));
    }

    /// <summary>The pointer-handler census catches each bypass it exists for, planted where it
    /// binds: focus on a drag in the hold's move (#2096) and a focus move in
    /// the pointer read that move makes, both in the hold's real file; and, planted beside the
    /// shell, a command, a sentence or a focus move in a lambda, a method group, an override,
    /// one call deep, a registration, Mouse's attached registration, a change of what the
    /// pointer is directly over, a setter built in code and XAML's attribute and setter; an
    /// event or a handler the census cannot read; a method group on a virtual member, whose
    /// override moves the keys where the census would read only the empty body it names; and
    /// a focus move in a constructor declared in source that an override calls, and in a field
    /// initializer under a declared constructor and a property initializer under an implicit
    /// one, which the construction runs; a focus move on a change of what a mouse is directly
    /// over or of what holds a mouse or a stylus, in an override known by its
    /// DependencyPropertyChangedEventArgs, a subscription and a XAML attribute; a focus move on
    /// a mouse's or a stylus's capture gained or lost, in an override known by its
    /// MouseEventArgs or StylusEventArgs, a subscription, a registration with the routed
    /// event's field, Stylus's attached registration and a XAML attribute, and a stylus
    /// handler registered for an event the census cannot resolve; and a
    /// handler a call returns, refused as the KeysMoved walk refuses one for a
    /// static event, since only a method group or a lambda is read.</summary>
    [Theory]
    [InlineData("focus on a drag in the hold's move")]
    [InlineData("a focus move in the hold's pointer read")]
    [InlineData("a command run on enter")]
    [InlineData("a sentence on leave through a method group")]
    [InlineData("a focus move in a move override")]
    [InlineData("a focus move one call deep in a cursor query")]
    [InlineData("a focus move through a registration")]
    [InlineData("a focus move through Mouse's attached registration")]
    [InlineData("a focus move on a change of what the pointer is directly over")]
    [InlineData("a focus move in a setter built in code")]
    [InlineData("an event the census cannot resolve")]
    [InlineData("a handler the census cannot read")]
    [InlineData("a focus move in a XAML attribute's handler")]
    [InlineData("a sentence in a XAML setter's handler")]
    [InlineData("a method group on a virtual member")]
    [InlineData("a focus move in a constructor a move override calls")]
    [InlineData("a focus move in a field initializer under a constructor a move override calls")]
    [InlineData("a focus move in a property initializer under an implicit constructor a leave override calls")]
    [InlineData("a focus move in an override of the change of what the pointer is directly over")]
    [InlineData("a focus move on a change of what holds the mouse")]
    [InlineData("a focus move in an override of a change of what holds the stylus within")]
    [InlineData("a focus move in a XAML attribute's handler of a change of what the stylus is directly over")]
    [InlineData("a focus move in a mouse capture gain override")]
    [InlineData("a focus move on a mouse capture loss through a subscription")]
    [InlineData("a focus move on a stylus capture gain through a registration")]
    [InlineData("a focus move in a stylus capture loss override")]
    [InlineData("a focus move through Stylus's attached registration of a capture gain")]
    [InlineData("a focus move in a XAML attribute's handler of a stylus capture loss")]
    [InlineData("a stylus handler registered for an event the census cannot resolve")]
    [InlineData("a handler a call returns")]
    public void ThePointerHandlerCensusCatchesItsBypass(string bypass)
    {
        const string View = "<UserControl xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" "
            + "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" x:Class=\"SlateWindows.PlantedView\">";
        CSharpCompilation compilation = bypass switch
        {
            "focus on a drag in the hold's move" => PlantInto(
                InputManagerHookFile,
                "            if (PointerForTests() is { } now && now != At)",
                "            if (e.LeftButton == MouseButtonState.Pressed)\n            {\n                route.Focus();\n            }\n\n"
                + "            if (PointerForTests() is { } now && now != At)"),
            "a focus move in the hold's pointer read" => PlantInto(
                InputManagerHookFile,
                "        get => t_pointerForTests ?? NativePointer.Read;",
                "        get { Keyboard.ClearFocus(); return t_pointerForTests ?? NativePointer.Read; }"),
            "a command run on enter" => WithPlanted(
                "class PlantedEnter { void M(UIElement u, ICommand command) { u.MouseEnter += (_, _) => command.Execute(null); } }"),
            "a sentence on leave through a method group" => WithPlanted(
                "class PlantedLeave { void M(UIElement u) { u.MouseLeave += Left; } void Left(object sender, MouseEventArgs e) => AnnounceLeft(); void AnnounceLeft() { } }"),
            "a focus move in a move override" => WithPlanted(
                "class PlantedOverride : FrameworkElement { protected override void OnMouseMove(MouseEventArgs e) => Focus(); }"),
            "a focus move one call deep in a cursor query" => WithPlanted(
                "class PlantedCursor : FrameworkElement { protected override void OnQueryCursor(QueryCursorEventArgs e) => Land(); private void Land() => Keyboard.Focus(this); }"),
            "a focus move through a registration" => WithPlanted(
                "class PlantedRegistration { void M(UIElement u) { u.AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler(Moved)); } void Moved(object sender, MouseEventArgs e) => Keyboard.ClearFocus(); }"),
            "a focus move through Mouse's attached registration" => WithPlanted(
                "class PlantedAttached { void M(UIElement u) { Mouse.AddMouseEnterHandler(u, Entered); } void Entered(object sender, MouseEventArgs e) => Keyboard.ClearFocus(); }"),
            "a focus move on a change of what the pointer is directly over" => WithPlanted(
                "class PlantedDirectlyOver { void M(UIElement u) { u.IsMouseDirectlyOverChanged += (_, _) => Keyboard.ClearFocus(); } }"),
            "a focus move in a setter built in code" => WithPlanted(
                "class PlantedSetter { Style M() { var style = new Style(typeof(Border)); style.Setters.Add(new EventSetter(UIElement.MouseMoveEvent, new MouseEventHandler(Moved))); return style; } void Moved(object sender, MouseEventArgs e) => Keyboard.ClearFocus(); }"),
            "an event the census cannot resolve" => WithPlanted(
                "class PlantedUnresolved { void M(UIElement u, RoutedEvent route) { u.AddHandler(route, new MouseEventHandler(Moved)); } void Moved(object sender, MouseEventArgs e) { } }"),
            "a handler the census cannot read" => WithPlanted(
                "class PlantedDelegate { void M(UIElement u, MouseEventHandler moved) { u.MouseMove += moved; } }"),
            "a focus move in a XAML attribute's handler" => WithPlanted(
                "class PlantedView : UserControl { void Entered(object sender, MouseEventArgs e) => Keyboard.ClearFocus(); }"),
            "a method group on a virtual member" => WithPlanted(
                "class PlantedVirtual : FrameworkElement { internal PlantedVirtual() { MouseMove += Moved; } protected virtual void Moved(object sender, MouseEventArgs e) { } } "
                + "sealed class PlantedHidden : PlantedVirtual { protected override void Moved(object sender, MouseEventArgs e) => Keyboard.ClearFocus(); }"),
            "a focus move in a constructor a move override calls" => WithPlanted(
                "class PlantedBuilt : FrameworkElement { protected override void OnMouseMove(MouseEventArgs e) => _ = new PlantedLanding(); } "
                + "class PlantedLanding { internal PlantedLanding() => Keyboard.ClearFocus(); }"),
            "a focus move in a field initializer under a constructor a move override calls" => WithPlanted(
                "class PlantedSeated : FrameworkElement { protected override void OnMouseMove(MouseEventArgs e) => _ = new PlantedSeat(0); } "
                + "class PlantedSeat { private readonly IInputElement _landed = Keyboard.Focus(null); internal PlantedSeat(int at) { } }"),
            "a focus move in a property initializer under an implicit constructor a leave override calls" => WithPlanted(
                "class PlantedLeaving : FrameworkElement { protected override void OnMouseLeave(MouseEventArgs e) => _ = new PlantedLanded(); } "
                + "class PlantedLanded { internal IInputElement Landed { get; } = Keyboard.Focus(null); }"),
            "a focus move in an override of the change of what the pointer is directly over" => WithPlanted(
                "class PlantedDirectlyOverOverride : FrameworkElement { protected override void OnIsMouseDirectlyOverChanged(DependencyPropertyChangedEventArgs e) => Keyboard.ClearFocus(); }"),
            "a focus move on a change of what holds the mouse" => WithPlanted(
                "class PlantedCaptured { void M(UIElement u) { u.IsMouseCapturedChanged += (_, _) => Keyboard.ClearFocus(); } }"),
            "a focus move in an override of a change of what holds the stylus within" => WithPlanted(
                "class PlantedStylusWithin : FrameworkContentElement { protected override void OnIsStylusCaptureWithinChanged(DependencyPropertyChangedEventArgs e) => Keyboard.ClearFocus(); }"),
            "a focus move in a XAML attribute's handler of a change of what the stylus is directly over" => WithPlanted(
                "class PlantedView : UserControl { void Changed(object sender, DependencyPropertyChangedEventArgs e) => Keyboard.ClearFocus(); }"),
            "a focus move in a mouse capture gain override" => WithPlanted(
                "class PlantedGotCapture : FrameworkElement { protected override void OnGotMouseCapture(MouseEventArgs e) => Focus(); }"),
            "a focus move on a mouse capture loss through a subscription" => WithPlanted(
                "class PlantedLostCapture { void M(UIElement u) { u.LostMouseCapture += (_, _) => Keyboard.ClearFocus(); } }"),
            "a focus move on a stylus capture gain through a registration" => WithPlanted(
                "class PlantedStylusGot { void M(UIElement u) { u.AddHandler(Stylus.GotStylusCaptureEvent, new StylusEventHandler(Got)); } void Got(object sender, StylusEventArgs e) => Keyboard.ClearFocus(); }"),
            "a focus move in a stylus capture loss override" => WithPlanted(
                "class PlantedStylusLost : FrameworkElement { protected override void OnLostStylusCapture(StylusEventArgs e) => Keyboard.ClearFocus(); }"),
            "a focus move through Stylus's attached registration of a capture gain" => WithPlanted(
                "class PlantedStylusAttached { void M(UIElement u) { Stylus.AddGotStylusCaptureHandler(u, Got); } void Got(object sender, StylusEventArgs e) => Keyboard.ClearFocus(); }"),
            "a focus move in a XAML attribute's handler of a stylus capture loss" => WithPlanted(
                "class PlantedView : UserControl { void Lost(object sender, StylusEventArgs e) => Keyboard.ClearFocus(); }"),
            "a stylus handler registered for an event the census cannot resolve" => WithPlanted(
                "class PlantedStylusUnresolved { void M(UIElement u, RoutedEvent route) { u.AddHandler(route, new StylusEventHandler(Got)); } void Got(object sender, StylusEventArgs e) { } }"),
            "a handler a call returns" => WithPlanted(
                "class PlantedFactory { void M(UIElement u) { u.MouseMove += Build(); } static MouseEventHandler Build() => Moved; static void Moved(object sender, MouseEventArgs e) => Keyboard.ClearFocus(); }"),
            _ => WithPlanted(
                "class PlantedView : UserControl { void Left(object sender, MouseEventArgs e) => AnnounceLeft(); void AnnounceLeft() { } }"),
        };
        string? xaml = bypass switch
        {
            "a focus move in a XAML attribute's handler" => View + "<Border MouseEnter=\"Entered\" /></UserControl>",
            "a sentence in a XAML setter's handler" =>
                View + "<UserControl.Resources><Style TargetType=\"Border\"><EventSetter Event=\"MouseLeave\" Handler=\"Left\" /></Style></UserControl.Resources></UserControl>",
            "a focus move in a XAML attribute's handler of a change of what the stylus is directly over" =>
                View + "<Border IsStylusDirectlyOverChanged=\"Changed\" /></UserControl>",
            "a focus move in a XAML attribute's handler of a stylus capture loss" =>
                View + "<Border LostStylusCapture=\"Lost\" /></UserControl>",
            _ => null,
        };
        (string Name, XElement Root)[] files = xaml is null ? [] : [("Planted.xaml", XElement.Parse(xaml))];
        string plantedIn = bypass.Contains("the hold's", StringComparison.Ordinal) ? $"{InputManagerHookFile}:" : "Planted.";

        List<string> found = [.. PointerHandlerOffenders(compilation, files, TreesNamed(compilation, plantedIn.TrimEnd(':', '.'))).Offenders.Where(offender => offender.StartsWith(plantedIn, StringComparison.Ordinal))];
        Assert.True(found.Count > 0, $"the census admitted {bypass} in a pointer handler");
    }

    /// <summary>A pointer handler that only records what the pointer is over, in a lambda and
    /// through a method group, passes, and the census lists both: it refuses what a handler
    /// does, not that it is there.</summary>
    [Fact]
    public void APointerHandlerThatOnlyRecordsPasses()
    {
        CSharpCompilation planted = WithPlanted("class PlantedHover { bool _over; void M(UIElement u) { u.MouseEnter += (_, _) => _over = true; u.MouseMove += Moved; } "
            + "void Moved(object sender, MouseEventArgs e) => _over = e.LeftButton == MouseButtonState.Pressed; }");
        (List<string> offenders, List<string> listed) = PointerHandlerOffenders(planted, [], TreesNamed(planted, "Planted"));
        Assert.Equal(2, listed.Count(handler => handler.StartsWith("Planted.", StringComparison.Ordinal)));
        Assert.Empty(PlantedOnly(offenders));
    }

    /// <summary>
    /// WB-15 (#1307 item 3, WD9): a modeless window the shell owns admits
    /// every route the shell's own window admits, through the same check —
    /// <c>ShellSeal.Admit</c> subscribes exactly <see cref="RequiredGates"/>
    /// and the access-key gate, first on the window; every modeless window
    /// the shell shows (its own window aside) is admitted before its
    /// <c>Show</c>, in the same method — a <c>Show</c> the census cannot
    /// trace to an admitted local or field is an offender; no modal dialog
    /// is admitted; and <c>ShellSeal.ShellOf</c> resolves only the shell's
    /// window and admitted windows (one <c>Owner</c> hop, no walk), so an
    /// unadmitted modal's double-clicks stay its own.
    /// </summary>
    [Fact]
    public void TheOwnedWindowGuardHoldsEveryRouteTheShellsWindowHolds()
    {
        List<string> offenders = OwnedWindowOffenders(ShellCompilation.Compilation);
        Assert.True(
            offenders.Count == 0,
            "a window the shell owns is not held by the seal as the shell's own window is:\n  " + string.Join("\n  ", offenders));
    }

    private static List<string> SealReaderOffenders(IEnumerable<Unit> shell)
    {
        var offenders = new List<string>();
        foreach (Unit unit in shell.Where(unit => unit.Name != "CommandPaletteViewModel.cs"))
        {
            foreach (SyntaxNode read in unit.Root.DescendantNodes().Where(IsSealReference))
            {
                string? method = read.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
                if (method == Admission && unit.Name == "MainWindow.Seal.cs")
                {
                    continue;
                }

                string? property = read.Ancestors().OfType<PropertyDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
                if (method is null && property is not null && SealReadersAllowed.ContainsKey((unit.Name, property)))
                {
                    continue;
                }

                offenders.Add($"{unit.Name}:{Line(read)} reads the seal in {method ?? property ?? "a non-method member"}");
            }
        }

        return offenders;
    }

    private static bool IsSealReference(SyntaxNode node) => node switch
    {
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText == "IsSealed",
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText == "IsSealed",
        _ => false,
    };

    /// <summary>Every input handler the window declares — attributes on the
    /// XAML root, subscriptions and registrations on the window in code —
    /// must be the admission: each of the two key routes calls it first and
    /// returns, a record-only handler is exactly its pinned body
    /// (<see cref="RecordOnlyHandlers"/>), and every other handler is nothing
    /// but the call.</summary>
    private static (List<string> Offenders, HashSet<string> Gated) WindowRouteOffenders(
        XElement window, IReadOnlyList<Unit> sources)
    {
        var offenders = new List<string>();
        var gated = new HashSet<string>(StringComparer.Ordinal);

        foreach (XAttribute attribute in window.Attributes())
        {
            if (XamlMemberName(attribute) is not { } name || !IsInputEvent(name))
            {
                continue;
            }

            string where = $"MainWindow.xaml <Window {name}=\"{attribute.Value}\">";
            if (CheckHandler(attribute.Value, sources, where, offenders))
            {
                gated.Add(name);
            }
        }

        foreach (Unit unit in sources)
        {
            foreach (AssignmentExpressionSyntax subscription in unit.Root.DescendantNodes()
                .OfType<AssignmentExpressionSyntax>()
                .Where(assignment => assignment.IsKind(SyntaxKind.AddAssignmentExpression)))
            {
                string? target = subscription.Left switch
                {
                    IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                    MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access => access.Name.Identifier.ValueText,
                    _ => null,
                };
                if (target is not null && IsInputEvent(target))
                {
                    CheckHandlerExpression(subscription.Right, sources, $"{unit.Name}:{Line(subscription)} {target} +=", offenders);
                }
            }
        }

        foreach (InvocationExpressionSyntax registration in Registrations(sources))
        {
            SeparatedSyntaxList<ArgumentSyntax> arguments = registration.ArgumentList.Arguments;
            // AddHandler(event, handler, …) and X.AddYHandler(this, handler)
            // both carry the handler second.
            ExpressionSyntax? handler = arguments.Count > 1 ? arguments[1].Expression : null;
            string where = $"{Line(registration)} {CSharpSource.Normalize(registration.Expression)}";
            if (handler is null)
            {
                offenders.Add($"{where}: no handler argument the census can read");
                continue;
            }

            CheckHandlerExpression(handler, sources, where, offenders);
        }

        return (offenders, gated);
    }

    /// <summary>Handler registrations on the window itself: a bare or
    /// <c>this.</c> <c>AddHandler</c>, and a static
    /// <c>X.AddSomethingHandler(this, handler)</c>.</summary>
    private static IEnumerable<InvocationExpressionSyntax> Registrations(IEnumerable<Unit> sources) =>
        sources.SelectMany(unit => unit.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            .Where(invocation => invocation.Expression switch
            {
                IdentifierNameSyntax { Identifier.ValueText: "AddHandler" } => true,
                MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name.Identifier.ValueText: "AddHandler" } => true,
                MemberAccessExpressionSyntax access =>
                    access.Name.Identifier.ValueText.StartsWith("Add", StringComparison.Ordinal)
                    && access.Name.Identifier.ValueText.EndsWith("Handler", StringComparison.Ordinal)
                    && invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression is ThisExpressionSyntax,
                _ => false,
            });

    private static void CheckHandlerExpression(
        ExpressionSyntax handler, IReadOnlyList<Unit> sources, string where, List<string> offenders)
    {
        ExpressionSyntax method = handler is ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 1 } creation
            ? creation.ArgumentList.Arguments[0].Expression
            : handler;
        if (method is not IdentifierNameSyntax identifier)
        {
            offenders.Add($"{where}: the handler is not a named method, so the admission cannot be checked");
            return;
        }

        CheckHandler(identifier.Identifier.ValueText, sources, where, offenders);
    }

    private static bool CheckHandler(string name, IReadOnlyList<Unit> sources, string where, List<string> offenders)
    {
        MethodDeclarationSyntax[] declarations = sources
            .SelectMany(unit => unit.Root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            .Where(method => method.Identifier.ValueText == name)
            .ToArray();
        if (declarations.Length != 1)
        {
            offenders.Add($"{where}: {declarations.Length} methods named {name} — the census reads exactly one");
            return false;
        }

        MethodDeclarationSyntax handler = declarations[0];
        string args = handler.ParameterList.Parameters.LastOrDefault()?.Identifier.ValueText ?? "e";
        string call = $"{Admission}({args})";
        bool isTheAdmission = handler.ExpressionBody is { } body
            ? CSharpSource.Normalize(body.Expression) == $"_={call}"
            : handler.Body is { Statements: [IfStatementSyntax only] } && CSharpSource.Normalize(only.Condition) == call;
        bool callsItFirst = KeyRoutes.Contains(name)
            && handler.Body?.Statements.FirstOrDefault() is { } first
            && CSharpSource.Normalize(first) == $"if({call}){{return;}}";
        bool isThePinnedRecord = RecordOnlyHandlers.TryGetValue(name, out string? pinned)
            && handler.Body is { } recordBody
            && CSharpSource.Normalize(recordBody) == pinned;
        if (!isTheAdmission && !callsItFirst && !isThePinnedRecord)
        {
            offenders.Add($"{where}: {name} is not the seal's admission (it must be `_ = {call}`, one "
                + $"`if ({call})`, or, for a key route, begin `if ({call}) {{ return; }}`, or, for a "
                + "record-only handler, be exactly its pinned body)");
            return false;
        }

        return true;
    }

    /// <summary>Whether a window event (a CLR event on <c>Window</c>, or an
    /// attached <c>Owner.Event</c>) carries input. A drag's arguments are
    /// routed arguments, not input arguments, and a drop is input all the
    /// same (CB-38).</summary>
    private static bool IsInputEvent(string name)
    {
        Type? args;
        int dot = name.LastIndexOf('.');
        if (dot < 0)
        {
            args = typeof(Window).GetEvent(name, BindingFlags.Public | BindingFlags.Instance)?
                .EventHandlerType?.GetMethod("Invoke")?.GetParameters().LastOrDefault()?.ParameterType;
        }
        else
        {
            string owner = name[..dot];
            string routed = name[(dot + 1)..];
            args = EventManager.GetRoutedEvents()
                .FirstOrDefault(candidate => candidate.OwnerType.Name == owner && candidate.Name == routed)?
                .HandlerType.GetMethod("Invoke")?.GetParameters().LastOrDefault()?.ParameterType;
        }

        return args is not null
            && (typeof(InputEventArgs).IsAssignableFrom(args)
                || args == typeof(AccessKeyPressedEventArgs)
                || typeof(DragEventArgs).IsAssignableFrom(args));
    }

    /// <summary>What sees input the admission took, or sees it first: a
    /// listener registered past handled (outside the allowed list), a class
    /// handler for an input event, an input-manager hook.</summary>
    private static List<string> PastHandledOffenders(IEnumerable<Unit> shell)
    {
        var offenders = new List<string>();
        foreach (Unit unit in shell)
        {
            foreach (InvocationExpressionSyntax invocation in unit.Root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                string callee = invocation.Expression switch
                {
                    IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                    MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                    _ => string.Empty,
                };
                SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
                if (callee == "AddHandler" && PastHandled(invocation))
                {
                    string routed = CSharpSource.Normalize(arguments[0].Expression);
                    if (!PastHandledAllowed.ContainsKey((unit.Name, routed)))
                    {
                        offenders.Add($"{unit.Name}:{Line(invocation)} listens to {routed} past handled");
                    }
                }
                else if (callee == "RegisterClassHandler" && arguments.Count >= 2)
                {
                    string routed = CSharpSource.Normalize(arguments[1].Expression);
                    bool theDoubleClickGate = unit.Name == "MainWindow.Seal.cs" && DoubleClickEvents.Contains(routed);
                    bool aReviewedBubble = BubblingClassHandlersAllowed.ContainsKey((unit.Name, routed))
                        && !routed.Contains(".Preview", StringComparison.Ordinal)
                        && arguments.Count == 3;
                    if (!IsKnownNonInput(routed) && !theDoubleClickGate && !aReviewedBubble
                        && !ClassHandlerAllowed.ContainsKey((unit.Name, routed)))
                    {
                        offenders.Add($"{unit.Name}:{Line(invocation)} registers a class handler for {routed} "
                            + "(a class handler runs before the window's own; name it here only if it carries no input)");
                    }
                }
            }

            // CB-38: Touch.FrameReported hears every touch frame, and a stylus
            // plug-in hears pen and touch on the stylus thread, both ahead of
            // the window's routes.
            foreach (SyntaxNode hook in unit.Root.DescendantNodes().Where(node => node is IdentifierNameSyntax
            {
                Identifier.ValueText: "InputManager" or "ThreadPreprocessMessage" or "ThreadFilterMessage" or "FrameReported" or "StylusPlugIns",
            }))
            {
                if (AnAllowedInputManagerHook(unit, hook))
                {
                    continue;
                }

                offenders.Add($"{unit.Name}:{Line(hook)} hooks {CSharpSource.Normalize(hook)} — input seen ahead of the window's routes");
            }

            offenders.AddRange(InputManagerHookShapeOffenders(unit));
            offenders.AddRange(FocusGuardShapeOffenders(unit));
            offenders.AddRange(FocusObserverShapeOffenders(unit));
        }

        return offenders;
    }

    /// <summary>Whether <paramref name="hook"/> is the reviewed subscription
    /// <c>InputManager.Current.PreProcessInput += Handler</c> in the file
    /// <see cref="InputManagerHooksAllowed"/> names it for.</summary>
    private static bool AnAllowedInputManagerHook(Unit unit, SyntaxNode hook) =>
        hook is IdentifierNameSyntax { Identifier.ValueText: "InputManager" }
        && hook.Ancestors().OfType<AssignmentExpressionSyntax>().FirstOrDefault() is { } subscription
        && subscription.IsKind(SyntaxKind.AddAssignmentExpression)
        && CSharpSource.Normalize(subscription.Left) == "InputManager.Current.PreProcessInput"
        && InputManagerHooksAllowed.ContainsKey((unit.Name, CSharpSource.Normalize(subscription.Right)));

    /// <summary>Each allowed hook's handler in its file, once, with exactly its reviewed
    /// body: a handler that grew to act on input is no longer the one reviewed.</summary>
    private static IEnumerable<string> InputManagerHookShapeOffenders(Unit unit)
    {
        foreach (((string file, string handler), string body) in InputManagerHookBodies)
        {
            if (file != unit.Name)
            {
                continue;
            }

            MethodDeclarationSyntax[] declared = [.. unit.Root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.ValueText == handler)];
            if (declared.Length != 1 || declared[0].Body is not { } actual)
            {
                yield return $"{file}: the reviewed input-manager handler {handler} is declared {declared.Length} times, or has no body";
            }
            else if (CSharpSource.Normalize(actual) != body)
            {
                yield return $"{file}: {handler} is not exactly its reviewed body — it is {CSharpSource.Normalize(actual)}";
            }
        }

        if (unit.Name != InputManagerHookFile)
        {
            yield break;
        }

        ILookup<string, SyntaxNode> parts = InputManagerHookPartsIn(unit.Root).ToLookup(part => part.Part, part => part.Node);
        foreach ((string part, string text) in InputManagerHookParts)
        {
            SyntaxNode[] found = [.. parts[part]];
            if (found.Length != 1 || CSharpSource.Normalize(found[0]) != text)
            {
                yield return $"{unit.Name}: the hook's part {part} is declared {found.Length} times, or not exactly as reviewed — it is "
                    + string.Join(" | ", found.Select(CSharpSource.Normalize));
            }
        }
    }

    /// <summary>The nodes in <paramref name="root"/> that stand for a pinned part of the hook,
    /// by the part's name: a one-variable field by its variable, a property or type by its
    /// name, an <c>if</c> by its condition.</summary>
    private static IEnumerable<(string Part, SyntaxNode Node)> InputManagerHookPartsIn(SyntaxNode root)
    {
        foreach (SyntaxNode node in root.DescendantNodes())
        {
            string? part = node switch
            {
                FieldDeclarationSyntax field => string.Join(",", field.Declaration.Variables.Select(variable => variable.Identifier.ValueText)),
                PropertyDeclarationSyntax property => property.Identifier.ValueText,
                BaseTypeDeclarationSyntax type => type.Identifier.ValueText,
                IfStatementSyntax test => $"if({CSharpSource.Normalize(test.Condition)})",
                _ => null,
            };
            if (part is not null && InputManagerHookParts.ContainsKey(part))
            {
                yield return (part, node);
            }
        }
    }

    /// <summary>What the syntax can't see of the one allowed input-manager hook, read where
    /// it binds: the shell subscribes to the input manager's events exactly once, in
    /// <see cref="InputManagerHookFile"/> at the shell's root, to the owning type's own reviewed
    /// method (not a local, a local function or another type's method of that name), and
    /// nothing in the shell replaces the read it makes.</summary>
    private static List<string> InputManagerHookBindingOffenders(CSharpCompilation compilation)
    {
        var offenders = new List<string>();
        var sites = new List<string>();
        string hookPath = Path.GetFullPath(Path.Combine(SourceText.ShellSourceRoot(), InputManagerHookFile));
        foreach (SyntaxTree tree in compilation.SyntaxTrees.Where(tree => !tree.FilePath.EndsWith(".g.cs", StringComparison.Ordinal)))
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            string file = Path.GetFileName(tree.FilePath);
            bool hookFile = string.Equals(Path.GetFullPath(tree.FilePath), hookPath, StringComparison.OrdinalIgnoreCase);
            SyntaxNode[] pinned = hookFile
                ? [.. InputManagerHookPartsIn(tree.GetRoot()).Select(part => part.Node),
                    .. tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                        .Where(method => InputManagerHookBodies.ContainsKey((InputManagerHookFile, method.Identifier.ValueText)))]
                : [];
            if (hookFile)
            {
                offenders.AddRange(InputManagerHookNameOffenders(compilation, model, file, pinned));
            }

            // The hook's state is named only inside its pinned parts: no other read or write,
            // tuple target, ref alias or escape of it, anywhere in the shell.
            foreach (SimpleNameSyntax name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>()
                .Where(name => InputManagerHookState.Contains(name.Identifier.ValueText)))
            {
                ISymbol? named = model.GetSymbolInfo(name) is var target ? target.Symbol ?? target.CandidateSymbols.FirstOrDefault() : null;
                if (named is { ContainingType.Name: InputManagerHookOwner } && !pinned.Any(part => part.Span.Contains(name.Span)))
                {
                    offenders.Add($"{file}:{Line(name)} names the hook's state outside its reviewed parts: {CSharpSource.Normalize(name.Parent!)}");
                }
            }

            // The kind first: only a += subscribes, and reading it binds nothing.
            foreach (AssignmentExpressionSyntax assignment in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>()
                .Where(assignment => assignment.IsKind(SyntaxKind.AddAssignmentExpression)))
            {
                ISymbol? left = model.GetSymbolInfo(assignment.Left) is var target ? target.Symbol ?? target.CandidateSymbols.FirstOrDefault() : null;

                if (left is not IEventSymbol { ContainingType.Name: "InputManager" })
                {
                    continue;
                }

                sites.Add($"{file}:{Line(assignment)} {CSharpSource.Normalize(assignment)}");
                ISymbol? handler = model.GetSymbolInfo(assignment.Right) is var bound ? bound.Symbol ?? bound.CandidateSymbols.FirstOrDefault() : null;
                bool reviewed = string.Equals(Path.GetFullPath(tree.FilePath), hookPath, StringComparison.OrdinalIgnoreCase)
                    && handler is IMethodSymbol
                    {
                        MethodKind: MethodKind.Ordinary,
                        ContainingType: { Name: InputManagerHookOwner, ContainingType: null },
                    } method
                    && InputManagerHookBodies.ContainsKey((InputManagerHookFile, method.Name))
                    && method.DeclaringSyntaxReferences.All(reference => reference.SyntaxTree == tree);
                if (!reviewed)
                {
                    offenders.Add($"{file}:{Line(assignment)} hooks the input manager with what was not reviewed: {CSharpSource.Normalize(assignment)} binds to {handler?.ToDisplayString() ?? "nothing"}");
                }
            }
        }

        if (sites.Count > InputManagerHooksAllowed.Count)
        {
            offenders.Add("the input manager is hooked more often than reviewed:\n    " + string.Join("\n    ", sites));
        }

        return offenders;
    }

    /// <summary>Each name in the hook's pinned parts binds to exactly the symbol it was reviewed
    /// with (<see cref="InputManagerHookBindings"/>), the shell's own from the shell and the
    /// rest from outside it, or to a local or parameter its own part declares. The same tokens
    /// can't then be pointed elsewhere: by a shadowing local, a nested <c>Mouse</c>, or a
    /// <c>using</c> alias for <c>ThreadStatic</c>.</summary>
    private static IEnumerable<string> InputManagerHookNameOffenders(
        CSharpCompilation compilation, SemanticModel model, string file, IEnumerable<SyntaxNode> pinned)
    {
        foreach (SyntaxNode part in pinned)
        {
            foreach (SimpleNameSyntax name in part.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
            {
                SymbolInfo info = model.GetSymbolInfo(name);
                ISymbol? symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
                string? bound = symbol?.OriginalDefinition.ToDisplayString();
                bool reviewed = symbol switch
                {
                    null => false,
                    // A setter's value has no syntax of its own: its setter declares it.
                    ILocalSymbol or IParameterSymbol when (symbol.IsImplicitlyDeclared ? symbol.ContainingSymbol : symbol) is { } declared =>
                        declared.DeclaringSyntaxReferences.Length > 0
                        && declared.DeclaringSyntaxReferences.All(reference => reference.SyntaxTree == part.SyntaxTree && part.Span.Contains(reference.Span)),
                    _ => InputManagerHookBindings.Contains(bound!)
                        && SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, compilation.Assembly)
                            == bound!.StartsWith("SlateWindows.", StringComparison.Ordinal),
                };
                if (!reviewed)
                {
                    yield return $"{file}:{Line(name)} the hook's part names {name.Identifier.ValueText}, which binds to {bound ?? "nothing"}, not what was reviewed";
                }
            }
        }
    }

    /// <summary>W7-7 PR 4b's focus guard (contract 40 R-5 (h)) — with
    /// <see cref="FocusObserverFile"/>, one of the two files whose focus class
    /// handlers <see cref="ClassHandlerAllowed"/> names.</summary>
    private const string FocusGuardFile = "RegionFocusGuard.cs";

    /// <summary>The guard's registrations, exactly, as the last statements of
    /// its <c>Register()</c>: the scopes recorded past handled, the landing
    /// on the window's preview of a focus change, and a direct request told
    /// from WPF's re-evaluation past handled.</summary>
    private static readonly string[] FocusGuardRegistrations =
    [
        "EventManager.RegisterClassHandler(typeof(Window),Keyboard.GotKeyboardFocusEvent,newKeyboardFocusChangedEventHandler(Recorded),handledEventsToo:true);",
        "EventManager.RegisterClassHandler(typeof(Window),Keyboard.PreviewGotKeyboardFocusEvent,newKeyboardFocusChangedEventHandler(Guarded));",
        "EventManager.RegisterClassHandler(typeof(UIElement),Keyboard.PreviewLostKeyboardFocusEvent,newKeyboardFocusChangedEventHandler(Asked),handledEventsToo:true);",
    ];

    /// <summary>The guard's two past-handled callbacks, whole: each only
    /// records. <c>Guarded</c> is not pinned — it lands through the landings
    /// the shell registers, and pinning its text would bound nothing (AR-53's
    /// stance: a handler's body is code review's).</summary>
    private static readonly Dictionary<string, string> FocusGuardCallbacks = new()
    {
        ["Recorded"] = "{if(e.NewFocusisDependencyObjectfocusedandIInputElementinput&&!ReferenceEquals(sender,e.NewFocus)){"
            + "ScopesAtFocus.AddOrUpdate(input,ScopesOf(focused));"
            + "if(((focusedasFrameworkElement)?.DataContext??(focusedasFrameworkContentElement)?.DataContext)is{}context)"
            + "{ContextsAtFocus.AddOrUpdate(input,context);}else{ContextsAtFocus.Remove(input);}"
            + "if(focusedisListBoxItemorTreeViewItem&&ItemsControl.ItemsControlFromItemContainer(focused)is{}rows){"
            + "for(ItemsControllevel=rows;levelisTreeViewItemrow&&ItemsControl.ItemsControlFromItemContainer(row)is{}up;level=up){rows=up;}"
            + "RowsAtFocus.AddOrUpdate(input,rows);}}}",
        ["Asked"] = "{if(ReferenceEquals(sender,e.OriginalSource)&&e.OldFocusis{}old&&e.NewFocusis{}requested){"
            + "_directRequest=(newWeakReference<IInputElement>(old),newWeakReference<IInputElement>(requested));}}",
    };

    /// <summary>
    /// The focus guard in its exact shape (PR 4b codex round 2, F7; PR 8's
    /// precedent for its departure observer): <see cref="FocusGuardFile"/>
    /// registers exactly <see cref="FocusGuardRegistrations"/> — no other
    /// class handler, and those as the last statements of <c>Register()</c> —
    /// and its past-handled callbacks are exactly
    /// <see cref="FocusGuardCallbacks"/>. A wrong owner or callback, a
    /// registration more or elsewhere, a flipped <c>handledEventsToo</c>, or a
    /// recording callback that does more is an offender, whatever
    /// <see cref="ClassHandlerAllowed"/> names. Any other file: nothing.
    /// </summary>
    private static List<string> FocusGuardShapeOffenders(Unit unit)
    {
        var offenders = new List<string>();
        if (unit.Name != FocusGuardFile)
        {
            return offenders;
        }

        int registrations = unit.Root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Count(invocation => invocation.Expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText == "RegisterClassHandler",
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText == "RegisterClassHandler",
                _ => false,
            });
        MethodDeclarationSyntax[] register = unit.Root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(method => method.Identifier.ValueText == "Register")
            .ToArray();
        string[] registered = register is [{ Body: { } body }]
            ? body.Statements.TakeLast(FocusGuardRegistrations.Length).Select(statement => CSharpSource.Normalize(statement)).ToArray()
            : [];
        if (!registered.SequenceEqual(FocusGuardRegistrations) || registrations != FocusGuardRegistrations.Length)
        {
            offenders.Add($"{unit.Name}: the focus guard's class handlers are not exactly its intended registrations — "
                + $"{registrations} registration(s) in the file, and Register() ends [{string.Join(" ", registered)}]");
        }

        foreach ((string name, string expected) in FocusGuardCallbacks)
        {
            MethodDeclarationSyntax[] declared = unit.Root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.ValueText == name)
                .ToArray();
            string actual = declared is [{ Body: { } callback }] ? CSharpSource.Normalize(callback) : "(not one method)";
            if (declared is not [{ } only] || !only.Modifiers.Any(SyntaxKind.StaticKeyword) || actual != expected)
            {
                offenders.Add($"{unit.Name}: the focus guard's callback {name} is not exactly its intended handler, "
                    + $"which only records — it is {actual}");
            }
        }

        return offenders;
    }

    /// <summary>W7-7 PR 8's departure observer (contract 40 OD-12) — with
    /// <see cref="FocusGuardFile"/>, one of the two files whose focus class
    /// handlers <see cref="ClassHandlerAllowed"/> names.</summary>
    private const string FocusObserverFile = "EditorLandingSlot.cs";

    /// <summary>The observer's owners: every input element kind, so a popup's
    /// and a context menu's focus is seen.</summary>
    private const string FocusObserverOwners = "new[]{typeof(UIElement),typeof(ContentElement),typeof(UIElement3D)}";

    /// <summary>The observer's registrations, the whole of its static
    /// constructor's one loop over <see cref="FocusObserverOwners"/> — two
    /// statements, six registrations at run time — each past handled, each to
    /// its own callback.</summary>
    private static readonly string[] FocusObserverRegistrations =
    [
        "EventManager.RegisterClassHandler(owner,Keyboard.GotKeyboardFocusEvent,newKeyboardFocusChangedEventHandler(OnGotKeyboardFocus),handledEventsToo:true);",
        "EventManager.RegisterClassHandler(owner,Keyboard.LostKeyboardFocusEvent,newKeyboardFocusChangedEventHandler(OnLostKeyboardFocus),handledEventsToo:true);",
    ];

    /// <summary>The observer's callbacks, whole: each hands the transition to
    /// the window slots and does nothing else.</summary>
    private static readonly Dictionary<string, string> FocusObserverCallbacks = new()
    {
        ["OnGotKeyboardFocus"] = "{if(ReferenceEquals(sender,e.NewFocus)){Transition(e.OldFocus,e.NewFocus);}}",
        ["OnLostKeyboardFocus"] = "{if(e.NewFocusisnull&&ReferenceEquals(sender,e.OldFocus)){Transition(e.OldFocus,null);}}",
    };

    /// <summary>
    /// The departure observer in its exact shape (codex on PR 8's merge with
    /// #1298): <see cref="FocusObserverFile"/> registers exactly
    /// <see cref="FocusObserverRegistrations"/> — no other class handler, and
    /// those only as the whole body of ONE loop over exactly
    /// <see cref="FocusObserverOwners"/> in its static constructor — and its
    /// callbacks are exactly <see cref="FocusObserverCallbacks"/>. A wrong
    /// owner or callback, a registration more, one not past handled, or a
    /// handler that does more is an offender, whatever
    /// <see cref="ClassHandlerAllowed"/> names. Any other file: nothing.
    /// </summary>
    private static List<string> FocusObserverShapeOffenders(Unit unit)
    {
        var offenders = new List<string>();
        if (unit.Name != FocusObserverFile)
        {
            return offenders;
        }

        int registrations = unit.Root.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Count(invocation => invocation.Expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText == "RegisterClassHandler",
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText == "RegisterClassHandler",
                _ => false,
            });
        ForEachStatementSyntax[] loops = unit.Root.DescendantNodes()
            .OfType<ConstructorDeclarationSyntax>()
            .Where(constructor => constructor.Modifiers.Any(SyntaxKind.StaticKeyword))
            .SelectMany(constructor => constructor.DescendantNodes().OfType<ForEachStatementSyntax>())
            .Where(loop => loop.Identifier.ValueText == "owner"
                && CSharpSource.Normalize(loop.Expression) == FocusObserverOwners)
            .ToArray();
        string[] registered = loops is [{ Statement: BlockSyntax body }]
            ? body.Statements.Select(statement => CSharpSource.Normalize(statement)).ToArray()
            : [];
        if (!registered.SequenceEqual(FocusObserverRegistrations) || registrations != FocusObserverRegistrations.Length)
        {
            offenders.Add($"{unit.Name}: the departure observer's class handlers are not exactly its intended "
                + $"registrations — {registrations} registration(s) in the file, and the static constructor's loop "
                + $"over {FocusObserverOwners} registers [{string.Join(" ", registered)}]");
        }

        foreach ((string name, string expected) in FocusObserverCallbacks)
        {
            MethodDeclarationSyntax[] declared = unit.Root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.ValueText == name)
                .ToArray();
            if (declared is not [{ Body: { } callback } only]
                || !only.Modifiers.Any(SyntaxKind.StaticKeyword)
                || CSharpSource.Normalize(callback) != expected)
            {
                offenders.Add($"{unit.Name}: the departure observer's callback {name} is not exactly its intended "
                    + "handler, which only hands the transition to the window slots");
            }
        }

        foreach ((string name, string expected) in FocusObserverTransition)
        {
            MethodDeclarationSyntax[] declared = unit.Root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.ValueText == name)
                .ToArray();
            if (declared is not [{ Body: { } transition }] || CSharpSource.Normalize(transition) != expected)
            {
                offenders.Add($"{unit.Name}: the departure observer's {name} is not exactly its intended transition, "
                    + "which only withdraws or notes the held landing");
            }
        }

        return offenders;
    }

    /// <summary>The slots' half of the transition, whole: the observer hands
    /// it to each slot, a slot withdraws or notes its held landing (OD-12),
    /// and each slot tells its window the keys moved (CB-38b: the modal
    /// presentation reads where the keys are). Instance methods, so pinned
    /// apart from the callbacks.</summary>
    private static readonly Dictionary<string, string> FocusObserverTransition = new()
    {
        ["Transition"] = "{if(t_slotsisnot{Count:>0}slots){return;}"
            + "foreach(EditorLandingSlotslotinslots.ToArray()){slot.OnTransition(from,to);slot.KeysMoved?.Invoke();}}",
        ["OnTransition"] = "{if(Heldisnot{}held){return;}"
            + "if(t_parking>0||(fromisnull?_restoringActivation:!CanHoldKeys(from))){return;}"
            + "if(held.Target()is{}target&&IsWithin(toasDependencyObject,target)&&(!held.Entered||IsTerminalSeatInto(target)))"
            + "{held.Entered=true;return;}_=Withdraw();}",
    };

    /// <summary>Plan 47 CB-38b (F5): the file that holds the one subscription to the
    /// slot's KeysMoved.</summary>
    private const string KeysMovedSubscriberFile = "MainWindow.ShellRegions.cs";

    /// <summary>The one subscription, normalized: the window's modal presentation.</summary>
    private const string KeysMovedSubscription = "_editorLandings.KeysMoved+=RecomputeModalPresentation";

    /// <summary>What the presentation names directly, in its subscriber and in the
    /// recompute the subscriber hands the state to: the state's topmost surface, the
    /// recompute, the sheet-or-overlay test, its two flags and the canvas overlay probe's
    /// raise.</summary>
    private static readonly string[] PresentationCallees =
        ["OpenModalSurface", "ApplyModalPresentation", "IsASheetOrAnOverlay", "IsModalSurfaceOpen", "IsEditorPopoverModal", "RaiseShellOverlayChanged"];

    /// <summary>Plan 47 CB-38b (the delta red team's D5): the one subscription to the
    /// popover hosts' PresenceChanged, normalized: the window's handler, which recomputes
    /// the same presentation.</summary>
    private const string PresenceSubscription = "EditorInteractionPopoverHost.PresenceChanged+=EditorPopoverPresence_Changed";

    /// <summary>What the presence handler names directly: the recompute alone.</summary>
    private static readonly string[] PresenceCallees = ["RecomputeModalPresentation"];

    /// <summary>How deep the presentation's walk reads, from each subscriber at 0, by
    /// the shortest route. It is 10, the longest route the shell has today: the presence
    /// handler's route through the canvas overlay's raise to the graph surface's tooltip.
    /// EditorPopoverPresence_Changed calls RecomputeModalPresentation (1), which calls
    /// ApplyModalPresentation (2), which calls CanvasSurfaceView.RaiseShellOverlayChanged
    /// (3), whose raise runs GraphDiagramView.UpdateTooltip (4); then NodeViewRect (5),
    /// ScaledDiameter (6), Display (7), GraphDocumentViewModel.DiagramDisplay (8) and
    /// CurrentConfig (9), and GraphPreferencesViewModel.CurrentConfig (10). The KeysMoved
    /// subscriber reaches each one call sooner. A method or an accessor with a body that
    /// only a deeper route reaches is reported as a cut-off (<see cref="WalkFromRoot"/>),
    /// so a deeper route fails the census until the depth is raised.</summary>
    private const int PresentationWalkDepth = 10;

    /// <summary>What the presentation's walk refuses, said with each offender.</summary>
    private const string PresentationRule = "the modal presentation moves no keys, runs no command and speaks nothing";

    /// <summary>How many steps a static event's handler is traced back through a field,
    /// a property, a local or a parameter to the method or lambda it holds: a popup
    /// gate's field, set from its constructor's parameter, set from the method group
    /// each surface hands it, is two.</summary>
    private const int HandlerResolutionBudget = 3;

    /// <summary>Plan 47 CB-38b (F5, D5): one subscription each to the slot's KeysMoved and
    /// to the hosts' PresenceChanged, both in <see cref="KeysMovedSubscriberFile"/>; each
    /// handler's direct callees (and those of the recompute the KeysMoved subscriber hands
    /// the state to); and anything either reaches that moves the keys, runs a command or
    /// speaks.</summary>
    private static List<string> KeysMovedOffenders(CSharpCompilation compilation)
    {
        var offenders = new List<string>();
        var walk = new PresentationWalk(compilation, offenders);
        (MethodDeclarationSyntax Body, SemanticModel Model)? keysMoved = SubscriberOf(
            compilation, "KeysMoved", "EditorLandingSlot", KeysMovedSubscription, parameters: 0, offenders);
        (MethodDeclarationSyntax Body, SemanticModel Model)? presence = SubscriberOf(
            compilation, "PresenceChanged", "EditorInteractionPopoverHost", PresenceSubscription, parameters: 2, offenders);

        if (keysMoved is { } subscriber)
        {
            // Its direct callees, and those of the recompute it hands the state to.
            foreach ((SyntaxNode body, SemanticModel model) in PresentationBodies(compilation, subscriber.Body, subscriber.Model))
            {
                foreach (string named in SourceMembersNamed(body, model).Where(named => !PresentationCallees.Contains(named, StringComparer.Ordinal)))
                {
                    offenders.Add($"the modal presentation's {(body as MethodDeclarationSyntax)?.Identifier.ValueText} names {named}, which is none of "
                        + $"its reviewed callees ({string.Join(", ", PresentationCallees)})");
                }
            }

            WalkFromRoot(walk, subscriber.Body, subscriber.Model);
        }

        if (presence is { } handler)
        {
            foreach (string named in SourceMembersNamed(handler.Body, handler.Model).Where(named => !PresenceCallees.Contains(named, StringComparer.Ordinal)))
            {
                offenders.Add($"the presence handler {handler.Body.Identifier.ValueText} names {named}, which is none of its reviewed callees "
                    + $"({string.Join(", ", PresenceCallees)})");
            }

            WalkFromRoot(walk, handler.Body, handler.Model);
        }

        return offenders;
    }

    /// <summary>The one handler of <paramref name="eventName"/> on
    /// <paramref name="owner"/> in the shell, bound: its declaration when the only
    /// subscription is <paramref name="subscription"/> in
    /// <see cref="KeysMovedSubscriberFile"/>, else an offender and null.</summary>
    private static (MethodDeclarationSyntax Body, SemanticModel Model)? SubscriberOf(
        CSharpCompilation compilation, string eventName, string owner, string subscription, int parameters, List<string> offenders)
    {
        var sites = new List<string>();
        MethodDeclarationSyntax? found = null;
        foreach (SyntaxTree tree in compilation.SyntaxTrees.Where(tree => !tree.FilePath.EndsWith(".g.cs", StringComparison.Ordinal)))
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            foreach (AssignmentExpressionSyntax add in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>()
                .Where(assignment => assignment.IsKind(SyntaxKind.AddAssignmentExpression)
                    && ShellCompilation.CanName(assignment.Left, eventName)))
            {
                if (model.GetSymbolInfo(add.Left).Symbol is not IEventSymbol symbol || symbol.Name != eventName || symbol.ContainingType.Name != owner)
                {
                    continue;
                }

                string file = Path.GetFileName(tree.FilePath);
                sites.Add($"{file}:{Line(add)} {CSharpSource.Normalize(add)}");
                if (file == KeysMovedSubscriberFile
                    && CSharpSource.Normalize(add) == subscription
                    && model.GetSymbolInfo(add.Right) is var bound
                    && (bound.Symbol ?? bound.CandidateSymbols.FirstOrDefault()) is IMethodSymbol method)
                {
                    found = method.OriginalDefinition.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
                        .OfType<MethodDeclarationSyntax>().FirstOrDefault(declaration => declaration.ParameterList.Parameters.Count == parameters);
                }
            }
        }

        if (sites.Count != 1 || found is null)
        {
            offenders.Add($"{owner}.{eventName} is subscribed at [{string.Join("; ", sites)}]: only {KeysMovedSubscriberFile}'s {subscription} may hear it");
            return null;
        }

        return (found, ShellCompilation.ModelOf(compilation, found.SyntaxTree));
    }

    /// <summary>The subscriber's body, and the bodies of the methods it calls that are
    /// declared beside it in <see cref="KeysMovedSubscriberFile"/> (the recompute).</summary>
    private static IEnumerable<(SyntaxNode Body, SemanticModel Model)> PresentationBodies(
        CSharpCompilation compilation, MethodDeclarationSyntax subscriber, SemanticModel model)
    {
        yield return (subscriber, model);
        foreach (InvocationExpressionSyntax call in subscriber.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(call).Symbol is IMethodSymbol callee)
            {
                foreach (MethodDeclarationSyntax declaration in callee.OriginalDefinition.DeclaringSyntaxReferences
                    .Select(reference => reference.GetSyntax()).OfType<MethodDeclarationSyntax>()
                    .Where(declaration => Path.GetFileName(declaration.SyntaxTree.FilePath) == KeysMovedSubscriberFile))
                {
                    yield return (declaration, ShellCompilation.ModelOf(compilation, declaration.SyntaxTree));
                }
            }
        }
    }

    /// <summary>The methods and properties declared in source that <paramref name="body"/>
    /// names: a call, a method group or a property read or written.</summary>
    private static IEnumerable<string> SourceMembersNamed(SyntaxNode body, SemanticModel model) =>
        body.DescendantNodes().OfType<SimpleNameSyntax>()
            .Select(name => model.GetSymbolInfo(name).Symbol)
            .Where(symbol => symbol is IMethodSymbol { DeclaringSyntaxReferences.Length: > 0 } or IPropertySymbol { DeclaringSyntaxReferences.Length: > 0 })
            .Select(symbol => symbol!.Name)
            .Where(name => body is not MethodDeclarationSyntax declaration || name != declaration.Identifier.ValueText)
            .Distinct(StringComparer.Ordinal);

    /// <summary>One presentation walk's state: the compilation, the offenders, and, for
    /// the root being walked, the shallowest depth each method, accessor or handler was
    /// read at and the route that first reached each one past the limit. The static
    /// events' subscriptions are indexed once, on the first raise the walk meets. The
    /// walk's own limit and rule are the presentation's unless a census gives its own,
    /// as the pointer handlers' does (#2180), which also reads the source constructors
    /// a handler calls.</summary>
    private sealed class PresentationWalk(
        CSharpCompilation compilation, List<string> offenders, int limit = PresentationWalkDepth, string rule = PresentationRule, bool readsConstructors = false)
    {
        private Dictionary<ISymbol, List<(ExpressionSyntax Handler, SemanticModel Model)>>? _subscriptions;

        internal CSharpCompilation Compilation { get; } = compilation;

        internal List<string> Offenders { get; } = offenders;

        /// <summary>The deepest call the walk reads, its root at 0.</summary>
        internal int Limit { get; } = limit;

        /// <summary>What the walk refuses, said with each offender.</summary>
        internal string Rule { get; } = rule;

        /// <summary>Whether a call to a constructor declared in source is read as a call
        /// to a method is, one call deeper, with the instance initializers it runs
        /// (<see cref="InstanceInitializers"/>), a type's implicit constructor
        /// included.</summary>
        internal bool ReadsConstructors { get; } = readsConstructors;

        internal Dictionary<(SyntaxTree Tree, Microsoft.CodeAnalysis.Text.TextSpan Span), int> Visited { get; } = [];

        internal Dictionary<(SyntaxTree Tree, Microsoft.CodeAnalysis.Text.TextSpan Span), string> CutOff { get; } = [];

        internal Dictionary<ISymbol, List<(ExpressionSyntax Handler, SemanticModel Model)>> Subscriptions =>
            _subscriptions ??= StaticEventSubscriptions(Compilation);
    }

    /// <summary>The walk from one subscriber, and then each method or accessor with a
    /// body that only a route longer than <see cref="PresentationWalkDepth"/> reached:
    /// an offender, so a callee the limit stops is never silent (#1955 comment
    /// 7260624608, G2).</summary>
    private static void WalkFromRoot(PresentationWalk walk, MethodDeclarationSyntax root, SemanticModel model)
    {
        walk.Visited.Clear();
        walk.CutOff.Clear();
        walk.Visited[(root.SyntaxTree, root.Span)] = 0;
        WalkPresentation(walk, root, model, 0, root.Identifier.ValueText);
        foreach (string path in walk.CutOff.Where(cut => !walk.Visited.ContainsKey(cut.Key)).Select(cut => cut.Value))
        {
            walk.Offenders.Add($"{path} is past PresentationWalkDepth ({walk.Limit}) and unread: raise the depth until the walk reads it");
        }
    }

    /// <summary>Everything the presentation reaches, <see cref="PresentationWalkDepth"/>
    /// calls deep through the methods and the property accessors declared in source,
    /// and through the handlers of each static event it raises
    /// (<see cref="RaisedStaticEvent"/>): none moves the keys, runs a command or speaks.
    /// A use of a property reaches only the accessors it runs
    /// (<see cref="AccessorsTheUseRuns"/>); a name inside a nameof runs nothing (G4);
    /// and each method, accessor or handler is read again whenever a shorter route
    /// reaches it (G2). The pointer handlers' census walks the same way, to the walk's
    /// own <see cref="PresentationWalk.Limit"/>, with its own
    /// <see cref="PresentationWalk.Rule"/>, and through the source constructors a
    /// handler calls and the instance initializers they run (#2180).</summary>
    private static void WalkPresentation(PresentationWalk walk, SyntaxNode body, SemanticModel model, int depth, string path)
    {
        foreach (SyntaxNode node in body.DescendantNodes(child => !IsNameOf(child, model)))
        {
            if (PresentationEffect(node, model) is { } effect)
            {
                walk.Offenders.Add($"{path} reaches {effect}: {walk.Rule}");
            }

            if (node is InvocationExpressionSyntax raise && RaisedStaticEvent(walk.Compilation, raise, model) is { } raised)
            {
                foreach ((SyntaxNode? handler, string name) in HandlersOf(walk, raised, new HashSet<ISymbol>(SymbolEqualityComparer.Default)))
                {
                    if (handler is null)
                    {
                        walk.Offenders.Add($"{path} raises {raised.Name} to {name}, which the walk cannot trace to a method or a lambda "
                            + $"and so cannot read: {walk.Rule}");
                    }
                    else
                    {
                        Follow(walk, handler, depth + 1, $"{path} → {raised.Name} → {name}");
                    }
                }

                continue;
            }

            // A call, or a property read or written; a method group handed on (a
            // subscription a lazy getter wires) runs nothing here. Where the walk reads
            // constructors, a new or a this or base initializer is a call too (#2180).
            if (model.GetSymbolInfo(node).Symbol is not { } symbol
                || !(node is InvocationExpressionSyntax && symbol is IMethodSymbol
                    || node is SimpleNameSyntax && symbol is IPropertySymbol
                    || walk.ReadsConstructors
                        && node is BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax
                        && symbol is IMethodSymbol { MethodKind: MethodKind.Constructor }))
            {
                continue;
            }

            string called = symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } constructor
                ? $"new {constructor.ContainingType.Name}"
                : symbol.Name;
            foreach (SyntaxReference reference in symbol.OriginalDefinition.DeclaringSyntaxReferences)
            {
                SyntaxNode declaration = reference.GetSyntax();
                IEnumerable<SyntaxNode> runs = declaration switch
                {
                    MethodDeclarationSyntax or LocalFunctionStatementSyntax or ConstructorDeclarationSyntax => [declaration],
                    PropertyDeclarationSyntax property => AccessorsTheUseRuns(property, node),
                    _ => [],
                };
                foreach (SyntaxNode run in runs)
                {
                    Follow(walk, run, depth + 1, $"{path} → {called}");
                }
            }

            // A construction runs the type's instance initializers at the constructor's
            // depth, under an implicit constructor as under a declared one.
            if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor } built)
            {
                foreach (SyntaxNode initializer in InstanceInitializers(built.ContainingType))
                {
                    Follow(walk, initializer, depth + 1, $"{path} → {called}");
                }
            }
        }
    }

    /// <summary>The initializers of <paramref name="type"/>'s instance fields, field-like
    /// events and auto-properties declared in source. Each construction of the type runs
    /// them once, under an implicit or a primary constructor as under a declared one, so
    /// they are read with every constructor, one that hands on to another of its type
    /// included. A lambda an initializer holds is read as if it ran, as the walk reads a
    /// lambda in any body.</summary>
    private static IEnumerable<SyntaxNode> InstanceInitializers(INamedTypeSymbol type) =>
        type.OriginalDefinition.GetMembers()
            .Where(member => !member.IsStatic)
            .SelectMany(member => member.DeclaringSyntaxReferences)
            .Select(reference => reference.GetSyntax() switch
            {
                VariableDeclaratorSyntax { Initializer: { } value } => value,
                PropertyDeclarationSyntax { Initializer: { } value } => value,
                _ => null,
            })
            .OfType<EqualsValueClauseSyntax>();

    /// <summary>Reads <paramref name="run"/> at <paramref name="depth"/> unless it was
    /// read at that depth or a shallower one; past the limit, notes the first route to
    /// a run with a body instead.</summary>
    private static void Follow(PresentationWalk walk, SyntaxNode run, int depth, string path)
    {
        (SyntaxTree, Microsoft.CodeAnalysis.Text.TextSpan) key = (run.SyntaxTree, run.Span);
        if (depth > walk.Limit)
        {
            if (HasBody(run))
            {
                walk.CutOff.TryAdd(key, path);
            }

            return;
        }

        if (walk.Visited.TryGetValue(key, out int seen) && seen <= depth)
        {
            return;
        }

        walk.Visited[key] = depth;
        WalkPresentation(walk, run, ShellCompilation.ModelOf(walk.Compilation, run.SyntaxTree), depth, path);
    }

    private static bool HasBody(SyntaxNode run) => run switch
    {
        BaseMethodDeclarationSyntax method => method.Body is not null || method.ExpressionBody is not null,
        LocalFunctionStatementSyntax local => local.Body is not null || local.ExpressionBody is not null,
        AccessorDeclarationSyntax accessor => accessor.Body is not null || accessor.ExpressionBody is not null,
        _ => true,
    };

    private static bool IsNameOf(SyntaxNode node, SemanticModel model) =>
        node is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } call
        && model.GetOperation(call) is INameOfOperation;

    /// <summary>The static event a delegate invocation raises: the event itself, or the
    /// static field a custom event's add accessor adds to (the canvas overlay's
    /// <c>t_shellOverlayChanged?.Invoke()</c>). #1955 comment 7258782228 (1): the
    /// overlay's popup gates run inside the presentation. An instance event is
    /// not followed: its handlers are per object, and the census cannot tell which
    /// object's raise this is.</summary>
    private static IEventSymbol? RaisedStaticEvent(CSharpCompilation compilation, InvocationExpressionSyntax raise, SemanticModel model)
    {
        if (model.GetSymbolInfo(raise).Symbol is not IMethodSymbol { MethodKind: MethodKind.DelegateInvoke })
        {
            return null;
        }

        ExpressionSyntax receiver = raise.Expression switch
        {
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Invoke" } access => access.Expression,
            MemberBindingExpressionSyntax when raise.Parent is ConditionalAccessExpressionSyntax chain => chain.Expression,
            _ => raise.Expression,
        };
        return model.GetSymbolInfo(receiver).Symbol switch
        {
            IEventSymbol { IsStatic: true } raised => raised.OriginalDefinition,
            IFieldSymbol { IsStatic: true } field => field.ContainingType.GetMembers().OfType<IEventSymbol>().FirstOrDefault(candidate =>
                candidate.IsStatic
                && candidate.AddMethod?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is { } add
                && add.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>().Any(assignment =>
                    assignment.IsKind(SyntaxKind.AddAssignmentExpression)
                    && SymbolEqualityComparer.Default.Equals(
                        ShellCompilation.ModelOf(compilation, add.SyntaxTree).GetSymbolInfo(assignment.Left).Symbol?.OriginalDefinition, field.OriginalDefinition)))
                ?.OriginalDefinition,
            _ => null,
        };
    }

    /// <summary>Every <c>E += handler</c> in the shell whose E is a static event, by
    /// event.</summary>
    private static Dictionary<ISymbol, List<(ExpressionSyntax Handler, SemanticModel Model)>> StaticEventSubscriptions(CSharpCompilation compilation)
    {
        var subscriptions = new Dictionary<ISymbol, List<(ExpressionSyntax Handler, SemanticModel Model)>>(SymbolEqualityComparer.Default);
        foreach (SyntaxTree tree in compilation.SyntaxTrees.Where(tree => !tree.FilePath.EndsWith(".g.cs", StringComparison.Ordinal)))
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            foreach (AssignmentExpressionSyntax add in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>()
                .Where(assignment => assignment.IsKind(SyntaxKind.AddAssignmentExpression)))
            {
                if (model.GetSymbolInfo(add.Left).Symbol is IEventSymbol { IsStatic: true } subscribed)
                {
                    if (!subscriptions.TryGetValue(subscribed.OriginalDefinition, out List<(ExpressionSyntax Handler, SemanticModel Model)>? handlers))
                    {
                        subscriptions[subscribed.OriginalDefinition] = handlers = [];
                    }

                    handlers.Add((add.Right, model));
                }
            }
        }

        return subscriptions;
    }

    /// <summary>What a raise of <paramref name="raised"/> runs: each subscription's
    /// handler traced to the method or the lambda it holds, or null with the written
    /// handler where the trace ends anywhere else. A subscription inside another
    /// static event's add accessor forwards that event's subscriptions.</summary>
    private static IEnumerable<(SyntaxNode? Run, string Name)> HandlersOf(PresentationWalk walk, IEventSymbol raised, HashSet<ISymbol> forwarded)
    {
        if (!forwarded.Add(raised) || !walk.Subscriptions.TryGetValue(raised, out List<(ExpressionSyntax Handler, SemanticModel Model)>? subscriptions))
        {
            yield break;
        }

        foreach ((ExpressionSyntax handler, SemanticModel model) in subscriptions)
        {
            if (model.GetSymbolInfo(handler).Symbol is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.EventAdd, AssociatedSymbol: IEventSymbol outer } })
            {
                foreach ((SyntaxNode? Run, string Name) inner in HandlersOf(walk, outer.OriginalDefinition, forwarded))
                {
                    yield return inner;
                }

                continue;
            }

            foreach (SyntaxNode? run in HandlerRuns(walk.Compilation, handler, model, HandlerResolutionBudget))
            {
                yield return (run, run switch
                {
                    MethodDeclarationSyntax method => method.Identifier.ValueText,
                    LocalFunctionStatementSyntax local => local.Identifier.ValueText,
                    null => $"{CSharpSource.Normalize(handler)} ({Path.GetFileName(handler.SyntaxTree.FilePath)}:{Line(handler)})",
                    _ => $"the lambda at {Path.GetFileName(run.SyntaxTree.FilePath)}:{Line(run)}",
                });
            }
        }
    }

    /// <summary>The methods and lambdas <paramref name="value"/> can hold, traced at most
    /// <paramref name="budget"/> steps back through a field, a property, a local or a
    /// parameter (its initializer, its simple assignments, and for a parameter the
    /// arguments its calls pass); null where the trace ends anywhere else. A method is
    /// taken only from a method group: a call (<c>E += BuildHandler()</c>) runs a factory
    /// whose result the walk does not read, so it is null, a handler the walk refuses,
    /// never the factory's own body (#1955).</summary>
    private static IEnumerable<SyntaxNode?> HandlerRuns(CSharpCompilation compilation, ExpressionSyntax value, SemanticModel model, int budget)
    {
        while (value is ParenthesizedExpressionSyntax parenthesized)
        {
            value = parenthesized.Expression;
        }

        if (value is AnonymousFunctionExpressionSyntax)
        {
            yield return value;
            yield break;
        }

        if (value is BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: [var wrapped] }
            && model.GetTypeInfo(value).Type is INamedTypeSymbol { TypeKind: TypeKind.Delegate })
        {
            foreach (SyntaxNode? run in HandlerRuns(compilation, wrapped.Expression, model, budget))
            {
                yield return run;
            }

            yield break;
        }

        SymbolInfo bound = model.GetSymbolInfo(value);
        ISymbol? symbol = bound.Symbol ?? bound.CandidateSymbols.FirstOrDefault();
        if (symbol is IMethodSymbol && value is not (SimpleNameSyntax or MemberAccessExpressionSyntax))
        {
            yield return null;
            yield break;
        }

        if (symbol is IMethodSymbol method)
        {
            SyntaxNode[] declarations = [.. method.OriginalDefinition.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
                .Where(declaration => declaration is MethodDeclarationSyntax or LocalFunctionStatementSyntax)];
            if (declarations.Length == 0)
            {
                yield return null;
            }

            foreach (SyntaxNode declaration in declarations)
            {
                yield return declaration;
            }

            yield break;
        }

        (ExpressionSyntax Value, SemanticModel Model)[] values = budget > 0 && symbol is IFieldSymbol or IPropertySymbol or ILocalSymbol or IParameterSymbol
            ? [.. ValuesOf(compilation, symbol)]
            : [];
        if (values.Length == 0)
        {
            yield return null;
        }

        foreach ((ExpressionSyntax assigned, SemanticModel at) in values)
        {
            foreach (SyntaxNode? run in HandlerRuns(compilation, assigned, at, budget - 1))
            {
                yield return run;
            }
        }
    }

    /// <summary>What <paramref name="symbol"/> is given: its initializer, every simple
    /// assignment to it (in its own file for a local or a parameter), and for a
    /// parameter every argument a call or a constructor initializer passes it.</summary>
    private static IEnumerable<(ExpressionSyntax Value, SemanticModel Model)> ValuesOf(CSharpCompilation compilation, ISymbol symbol)
    {
        ISymbol original = symbol.OriginalDefinition;
        foreach (SyntaxNode declared in original.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax()))
        {
            ExpressionSyntax? initial = declared switch
            {
                VariableDeclaratorSyntax variable => variable.Initializer?.Value,
                PropertyDeclarationSyntax property => property.Initializer?.Value,
                _ => null,
            };
            if (initial is not null)
            {
                yield return (initial, ShellCompilation.ModelOf(compilation, declared.SyntaxTree));
            }
        }

        IEnumerable<SyntaxTree> trees = symbol is ILocalSymbol or IParameterSymbol
            ? original.DeclaringSyntaxReferences.Select(reference => reference.SyntaxTree).Distinct()
            : compilation.SyntaxTrees.Where(tree => !tree.FilePath.EndsWith(".g.cs", StringComparison.Ordinal));
        foreach (SyntaxTree tree in trees)
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            foreach (AssignmentExpressionSyntax assignment in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>()
                .Where(assignment => assignment.IsKind(SyntaxKind.SimpleAssignmentExpression) && RightmostName(assignment.Left) == symbol.Name))
            {
                if (SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(assignment.Left).Symbol?.OriginalDefinition, original))
                {
                    yield return (assignment.Right, model);
                }
            }
        }

        if (symbol is not IParameterSymbol { ContainingSymbol: IMethodSymbol callee } parameter)
        {
            yield break;
        }

        foreach (SyntaxTree tree in compilation.SyntaxTrees.Where(tree => !tree.FilePath.EndsWith(".g.cs", StringComparison.Ordinal)))
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            foreach (SyntaxNode call in tree.GetRoot().DescendantNodes().Where(node => node switch
            {
                InvocationExpressionSyntax invocation => callee.MethodKind == MethodKind.Ordinary && RightmostName(invocation.Expression) == callee.Name,
                ObjectCreationExpressionSyntax created => callee.MethodKind == MethodKind.Constructor && RightmostName(created.Type) == callee.ContainingType.Name,
                ImplicitObjectCreationExpressionSyntax or ConstructorInitializerSyntax => callee.MethodKind == MethodKind.Constructor,
                _ => false,
            }))
            {
                IEnumerable<IArgumentOperation> arguments = model.GetOperation(call) switch
                {
                    IInvocationOperation invocation when SymbolEqualityComparer.Default.Equals(invocation.TargetMethod.OriginalDefinition, callee.OriginalDefinition)
                        => invocation.Arguments,
                    IObjectCreationOperation creation when SymbolEqualityComparer.Default.Equals(creation.Constructor?.OriginalDefinition, callee.OriginalDefinition)
                        => creation.Arguments,
                    _ => [],
                };
                foreach (IArgumentOperation argument in arguments.Where(argument => argument.Parameter?.Ordinal == parameter.Ordinal))
                {
                    if (argument.Syntax is ArgumentSyntax written)
                    {
                        yield return (written.Expression, model);
                    }
                }
            }
        }
    }

    private static string? RightmostName(SyntaxNode expression) => expression switch
    {
        SimpleNameSyntax name => name.Identifier.ValueText,
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax aliased => aliased.Name.Identifier.ValueText,
        _ => null,
    };

    /// <summary>What a use of a property runs, and so all the walk follows. Fail-safe:
    /// the getter alone only where the use is provably a plain read
    /// (<see cref="IsPlainRead"/>); every other position, and every use of a
    /// ref-returning property, follows every accessor, so the walk never sees less than
    /// the whole-property walk it replaced (the lead's ruling on the last delta red
    /// team's G1: a tuple deconstruction, x?.P = v, a parenthesized target and a nested
    /// initializer all follow both). An expression-bodied property has a getter alone. A
    /// plain read never runs the setter, so a setter that speaks (a group's ActiveTab
    /// activating the tab) is not reached by reading the property.</summary>
    private static IEnumerable<SyntaxNode> AccessorsTheUseRuns(PropertyDeclarationSyntax property, SyntaxNode use)
    {
        if (property.ExpressionBody is { } getter)
        {
            return [getter];
        }

        bool getterAlone = property.Type is not RefTypeSyntax && IsPlainRead(use);
        return property.AccessorList?.Accessors
            .Where(accessor => !getterAlone || accessor.IsKind(SyntaxKind.GetAccessorDeclaration))
            .Cast<SyntaxNode>()
            ?? [];
    }

    /// <summary>Whether a use of a property is provably a plain read: after climbing the
    /// name it ends (a member access's name, a ?. binding, a ?. chain it ends,
    /// parentheses), it stands where only a value is read: the receiver of a member
    /// access, an element access, an invocation or a ?. chain; the right side of an
    /// assignment; a by-value argument of a call or an indexer; a variable's or a
    /// parameter's initializer; a property pattern's member (a pattern only reads,
    /// and the host's KeysAreInAnOpenPopover reads the session's IsPopoverOpen so,
    /// whose setter the walk would otherwise follow to the limit); a return, an arrow
    /// body, a throw, an await, an
    /// interpolation, a cast, an is-pattern, a binary or conditional operand, a switch's
    /// subject, an if's or a while's condition; or a unary operand other than ++ or --.
    /// Anything else (an assignment's left side, a tuple element, an initializer's
    /// member, a ref or out argument, a position not listed) is not proved a read.</summary>
    private static bool IsPlainRead(SyntaxNode use)
    {
        SyntaxNode target = use;
        while (target.Parent is { } climbing)
        {
            if ((climbing is MemberAccessExpressionSyntax access && access.Name == target)
                || (climbing is MemberBindingExpressionSyntax binding && binding.Name == target)
                || (climbing is ConditionalAccessExpressionSyntax chain && chain.WhenNotNull == target)
                || climbing is ParenthesizedExpressionSyntax)
            {
                target = climbing;
                continue;
            }

            break;
        }

        return target.Parent switch
        {
            MemberAccessExpressionSyntax access => access.Expression == target,
            ConditionalAccessExpressionSyntax chain => chain.Expression == target,
            ElementAccessExpressionSyntax element => element.Expression == target,
            InvocationExpressionSyntax invocation => invocation.Expression == target,
            AssignmentExpressionSyntax assignment => assignment.Right == target,
            ArgumentSyntax argument => argument.RefKindKeyword.IsKind(SyntaxKind.None)
                && argument.Parent is ArgumentListSyntax or BracketedArgumentListSyntax,
            PrefixUnaryExpressionSyntax unary => !unary.IsKind(SyntaxKind.PreIncrementExpression)
                && !unary.IsKind(SyntaxKind.PreDecrementExpression),
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax or ParameterSyntax } => true,
            BaseExpressionColonSyntax { Parent: SubpatternSyntax } => true,
            SwitchExpressionSyntax switching => switching.GoverningExpression == target,
            SwitchStatementSyntax switching => switching.Expression == target,
            IfStatementSyntax branch => branch.Condition == target,
            WhileStatementSyntax loop => loop.Condition == target,
            ReturnStatementSyntax or ArrowExpressionClauseSyntax or ThrowStatementSyntax or ThrowExpressionSyntax
                or AwaitExpressionSyntax or InterpolationSyntax or CastExpressionSyntax or IsPatternExpressionSyntax
                or BinaryExpressionSyntax or ConditionalExpressionSyntax => true,
            _ => false,
        };
    }

    /// <summary>What the presentation may not do: move the keys (a Focus or MoveFocus,
    /// Keyboard's Focus or ClearFocus, FocusManager's SetFocusedElement), run a command,
    /// or speak (a Post, an Announce, a call of the announce funnel, an A11yEvent). Reading
    /// where the keys are is what it is for, and a funnel handed to a constructor speaks
    /// nothing.</summary>
    private static string? PresentationEffect(SyntaxNode node, SemanticModel model)
    {
        switch (node)
        {
            case InvocationExpressionSyntax funnel when funnel.Expression is IdentifierNameSyntax { Identifier.ValueText: "_announce" }
                || funnel.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "_announce" or "_announcer" } }
                || funnel.Parent is ConditionalAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "_announce" or "_announcer" } }:
                return "a call of the announce funnel";
            case BaseObjectCreationExpressionSyntax creation when IsA11yEvent(model.GetTypeInfo(creation).Type):
                return "an A11yEvent";
            case InvocationExpressionSyntax call when model.GetSymbolInfo(call).Symbol is IMethodSymbol method:
                if (method.Name is "Focus" or "MoveFocus" or "ClearFocus" or "SetFocusedElement")
                {
                    return $"{method.ContainingType.Name}.{method.Name}";
                }

                if (method.Name == "Execute"
                    && (method.ContainingType.Name == "ICommand" || method.ContainingType.AllInterfaces.Any(face => face.Name == "ICommand")))
                {
                    return "an ICommand's Execute";
                }

                return method.Name == "Post" || method.Name.StartsWith("Announce", StringComparison.Ordinal)
                    ? $"{method.ContainingType.Name}.{method.Name}"
                    : null;
            default:
                return null;
        }
    }

    /// <summary>What <c>OnTransition</c> may call: the held landing's
    /// withdrawal and target, and the reads that decide between them.</summary>
    private static readonly string[] TransitionCallees = ["Withdraw", "CanHoldKeys", "IsWithin", "IsTerminalSeatInto", "Target"];

    /// <summary>
    /// <c>OnTransition</c>'s call graph, two calls deep from it, bound
    /// through the shell's compilation: it calls only
    /// <see cref="TransitionCallees"/>, and no method on the way touches
    /// <c>Keyboard</c>, executes an <c>ICommand</c>, reads an
    /// <c>_announce</c> funnel or builds an <c>A11yEvent</c>.
    /// </summary>
    private static List<string> TransitionCallGraphOffenders(CSharpCompilation compilation)
    {
        var offenders = new List<string>();
        SyntaxTree tree = compilation.SyntaxTrees.Single(candidate => Path.GetFileName(candidate.FilePath) == FocusObserverFile);
        SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
        MethodDeclarationSyntax root = tree.GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(method => method.Identifier.ValueText == "OnTransition");
        foreach (InvocationExpressionSyntax call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol callee || !TransitionCallees.Contains(callee.Name))
            {
                offenders.Add($"OnTransition calls {CSharpSource.Normalize(call.Expression)}, which is none of its reviewed "
                    + $"callees ({string.Join(", ", TransitionCallees)})");
            }
        }

        WalkTransition(compilation, root, model, 0, "OnTransition", new HashSet<ISymbol>(SymbolEqualityComparer.Default), offenders);
        return offenders;
    }

    /// <summary>How deep the transition walk reads: <c>OnTransition</c> is
    /// 0; the held landing's delegates count as the body of the method that
    /// invokes them.</summary>
    private const int TransitionWalkDepth = 3;

    /// <summary>The held landing's delegate-backed members, by the
    /// constructor parameter whose delegate each invokes (WB-15 red team:
    /// <c>HeldEditorLanding.Withdraw()</c> is <c>_withdraw()</c>, so the walk
    /// follows the lambdas and method groups every
    /// <c>new HeldEditorLanding(…)</c> hands it).</summary>
    private static readonly Dictionary<string, (string Parameter, int Position)> HeldLandingDelegates = new()
    {
        ["Target"] = ("target", 0),
        ["Withdraw"] = ("withdraw", 2),
    };

    private static void WalkTransition(
        CSharpCompilation compilation, SyntaxNode body, SemanticModel model, int depth, string path, HashSet<ISymbol> visited, List<string> offenders)
    {
        foreach (SyntaxNode node in body.DescendantNodes())
        {
            string? effect = TransitionEffect(node, model);
            if (effect is not null)
            {
                offenders.Add($"{path} reaches {effect} — a focus transition only withdraws or notes the held landing");
            }

            if (depth < TransitionWalkDepth
                && node is InvocationExpressionSyntax invocation
                && model.GetSymbolInfo(invocation).Symbol is IMethodSymbol callee
                && visited.Add(callee.OriginalDefinition))
            {
                foreach (SyntaxReference reference in callee.OriginalDefinition.DeclaringSyntaxReferences)
                {
                    if (reference.GetSyntax() is MethodDeclarationSyntax or LocalFunctionStatementSyntax)
                    {
                        WalkTransition(
                            compilation, reference.GetSyntax(), ShellCompilation.ModelOf(compilation, reference.SyntaxTree),
                            depth + 1, $"{path} → {callee.Name}", visited, offenders);
                    }
                }

                if (callee.ContainingType.Name == "HeldEditorLanding"
                    && HeldLandingDelegates.TryGetValue(callee.Name, out (string Parameter, int Position) handed))
                {
                    WalkHeldLandingDelegates(compilation, handed, depth + 1, $"{path} → {callee.Name}", visited, offenders);
                }
            }
        }
    }

    /// <summary>Every delegate handed to a <c>HeldEditorLanding</c> for
    /// <paramref name="handed"/>: a lambda's body, or a method group's
    /// declaration, walked as the delegate-backed member's own body.</summary>
    private static void WalkHeldLandingDelegates(
        CSharpCompilation compilation, (string Parameter, int Position) handed, int depth, string path, HashSet<ISymbol> visited, List<string> offenders)
    {
        foreach (SyntaxTree tree in compilation.SyntaxTrees.Where(tree => !tree.FilePath.EndsWith(".g.cs", StringComparison.Ordinal)))
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            foreach (BaseObjectCreationExpressionSyntax creation in tree.GetRoot().DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            {
                if (model.GetTypeInfo(creation).Type?.Name != "HeldEditorLanding" || creation.ArgumentList is not { } arguments)
                {
                    continue;
                }

                ArgumentSyntax? argument = arguments.Arguments.FirstOrDefault(candidate => candidate.NameColon?.Name.Identifier.ValueText == handed.Parameter)
                    ?? (arguments.Arguments.Count > handed.Position && arguments.Arguments[handed.Position].NameColon is null
                        ? arguments.Arguments[handed.Position]
                        : null);
                if (argument is null)
                {
                    offenders.Add($"{Path.GetFileName(tree.FilePath)}:{Line(creation)} builds a HeldEditorLanding whose {handed.Parameter} the census cannot find");
                    continue;
                }

                string where = $"{path} ({Path.GetFileName(tree.FilePath)}:{Line(argument)})";
                if (argument.Expression is AnonymousFunctionExpressionSyntax lambda)
                {
                    WalkTransition(compilation, lambda, model, depth, where, visited, offenders);
                }
                else if (model.GetSymbolInfo(argument.Expression).Symbol is IMethodSymbol group)
                {
                    foreach (SyntaxReference reference in group.OriginalDefinition.DeclaringSyntaxReferences)
                    {
                        if (reference.GetSyntax() is MethodDeclarationSyntax declaration)
                        {
                            WalkTransition(
                                compilation, declaration, ShellCompilation.ModelOf(compilation, reference.SyntaxTree),
                                depth, $"{where} → {group.Name}", visited, offenders);
                        }
                    }
                }
                else
                {
                    offenders.Add($"{where}: the {handed.Parameter} handed to a HeldEditorLanding is neither a lambda nor a method group");
                }
            }
        }
    }

    /// <summary>What a node does that a focus transition may not: move the
    /// keys (any <c>Keyboard</c> member, bound — <c>using static</c>
    /// included — or <c>Focus</c>, <c>MoveFocus</c>,
    /// <c>FocusManager.SetFocusedElement</c>), run a command, or
    /// speak.</summary>
    private static string? TransitionEffect(SyntaxNode node, SemanticModel model)
    {
        switch (node)
        {
            case MemberAccessExpressionSyntax access when access.Expression is IdentifierNameSyntax { Identifier.ValueText: "Keyboard" }:
                return $"Keyboard.{access.Name.Identifier.ValueText}";
            case IdentifierNameSyntax { Identifier.ValueText: "_announce" }:
                return "the _announce funnel";
            case BaseObjectCreationExpressionSyntax creation when IsA11yEvent(model.GetTypeInfo(creation).Type):
                return "an A11yEvent";
            case InvocationExpressionSyntax call when model.GetSymbolInfo(call).Symbol is IMethodSymbol method:
                if (method.ContainingType.Name is "Keyboard" or "FocusManager")
                {
                    return $"{method.ContainingType.Name}.{method.Name}";
                }

                if (method.Name is "Focus" or "MoveFocus")
                {
                    return $"{method.ContainingType.Name}.{method.Name}";
                }

                if (method.Name == "Execute"
                    && (method.ContainingType.Name == "ICommand" || method.ContainingType.AllInterfaces.Any(face => face.Name == "ICommand")))
                {
                    return "an ICommand's Execute";
                }

                return null;
            default:
                return null;
        }
    }

    private static bool IsA11yEvent(ITypeSymbol? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (type.Name == "A11yEvent")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The modal-loop monitor, whose one HWND hook reads WM_ENABLE
    /// to learn that a native modal loop disabled the shell.</summary>
    private const string MonitorFile = "ShellModalLoopMonitor.cs";

    /// <summary>DS-12: the title bar, whose HWND hook answers Snap Layouts' hit test over
    /// maximize and draws that button's hover and press.</summary>
    private const string TitleBarFile = "MainWindow.TitleBar.cs";

    private const string MonitorHookBody = "{if(message==WmEnable){Recompute();}returnIntPtr.Zero;}";

    /// <summary>#2021: the announcement dispatcher, whose HWND hook reads WM_ACTIVATEAPP to learn
    /// that activation came to Slate's windows or left for another process's.</summary>
    private const string DispatcherFile = "AccessibilityNotificationDispatcher.cs";

    private const string ActivateAppHookBody =
        "{if(message==WmActivateApp){ActivateApp(wParam!=IntPtr.Zero,unchecked((uint)lParam.ToInt64()));}returnIntPtr.Zero;}";

    /// <summary>Every <c>AddHook</c> in the shell: exactly the monitor's,
    /// its <c>Hook</c> pinned whole, the title bar's, and the announcement
    /// dispatcher's, its <c>ActivateAppHook</c> pinned whole (#2021).</summary>
    private static List<string> HwndHookOffenders(IEnumerable<Unit> shell)
    {
        var offenders = new List<string>();
        int hooks = 0;
        foreach (Unit unit in shell)
        {
            foreach (InvocationExpressionSyntax hook in unit.Root.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(invocation => invocation.Expression switch
                {
                    MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText == "AddHook",
                    MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText == "AddHook",
                    _ => false,
                }))
            {
                hooks++;
                string? method = hook.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
                string arguments = CSharpSource.Normalize(hook.ArgumentList);
                bool monitors = unit.Name == MonitorFile && method == "Attach" && arguments == "(Hook)";
                bool titleBars = unit.Name == TitleBarFile && method == "AttachTitleBarHook" && arguments == "(TitleBarHook)";
                bool activations = unit.Name == DispatcherFile && method == "HookActivateApp" && arguments == "(ActivateAppHook)";
                if (!monitors && !titleBars && !activations)
                {
                    offenders.Add($"{unit.Name}:{Line(hook)} adds an HWND hook — it sees every message ahead of the window's routes");
                }
            }

            if (unit.Name == MonitorFile)
            {
                MethodDeclarationSyntax[] declared = unit.Root.DescendantNodes()
                    .OfType<MethodDeclarationSyntax>()
                    .Where(method => method.Identifier.ValueText == "Hook")
                    .ToArray();
                if (declared is not [{ Body: { } body }] || CSharpSource.Normalize(body) != MonitorHookBody)
                {
                    offenders.Add($"{unit.Name}: the modal-loop monitor's Hook is not exactly its WM_ENABLE read");
                }
            }

            if (unit.Name == TitleBarFile)
            {
                MethodDeclarationSyntax[] declared = unit.Root.DescendantNodes()
                    .OfType<MethodDeclarationSyntax>()
                    .Where(method => method.Identifier.ValueText == "TitleBarHook")
                    .ToArray();
                if (declared is not [{ Body: { } body }])
                {
                    offenders.Add($"{unit.Name}: the title bar's hook is not one TitleBarHook");
                }
                else
                {
                    foreach (SwitchLabelSyntax label in body.DescendantNodes().OfType<SwitchLabelSyntax>())
                    {
                        string[] messages = label.DescendantNodes()
                            .OfType<MemberAccessExpressionSyntax>()
                            .Where(access => access.Expression is IdentifierNameSyntax { Identifier.ValueText: "TitleBarChrome" })
                            .Select(access => access.Name.Identifier.ValueText)
                            .Where(name => name.StartsWith("Wm", StringComparison.Ordinal))
                            .ToArray();
                        if (messages is not [string message] || !message.StartsWith("WmNc", StringComparison.Ordinal))
                        {
                            offenders.Add($"{unit.Name}:{Line(label)} the title bar's hook reads more than a non-client mouse message");
                        }
                    }

                    if (body.DescendantNodes().OfType<IfStatementSyntax>().Any(statement => statement.Condition.ToString().Contains("message", StringComparison.Ordinal)))
                    {
                        offenders.Add($"{unit.Name}: the title bar's hook reads a message outside its switch");
                    }
                }
            }

            if (unit.Name == DispatcherFile)
            {
                MethodDeclarationSyntax[] declared = unit.Root.DescendantNodes()
                    .OfType<MethodDeclarationSyntax>()
                    .Where(method => method.Identifier.ValueText == "ActivateAppHook")
                    .ToArray();
                if (declared is not [{ Body: { } body }] || CSharpSource.Normalize(body) != ActivateAppHookBody)
                {
                    offenders.Add($"{unit.Name}: the announcement dispatcher's hook is not exactly its WM_ACTIVATEAPP read");
                }
            }
        }

        if (hooks != 3)
        {
            offenders.Add($"the shell adds {hooks} HWND hook(s); it adds exactly the modal-loop monitor's, the title bar's and the announcement dispatcher's");
        }

        return offenders;
    }

    /// <summary>Overrides on the window that take a routed input's
    /// arguments, a drag's and a mnemonic's included (CB-38), judged by the
    /// bound parameter type's inheritance, so an alias or a qualified name
    /// hides none (codex round 2 on CB-38).</summary>
    private static List<string> InputOverrideOffenders(CSharpCompilation compilation, IEnumerable<SyntaxTree>? scanned = null)
    {
        var offenders = new List<string>();
        foreach (SyntaxTree tree in scanned ?? SourceTrees(compilation))
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            foreach (MethodDeclarationSyntax method in tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(method) is { IsOverride: true } overriding
                    && IsMainWindow(overriding.ContainingType)
                    && overriding.Parameters.Any(parameter => IsInputArguments(compilation, parameter.Type)))
                {
                    offenders.Add($"{Path.GetFileName(tree.FilePath)}:{Line(method)} overrides {overriding.Name}: the window's class "
                        + "handling runs before its own preview handlers, so the admission cannot take that input first");
                }
            }
        }

        return offenders;
    }

    /// <summary>Whether <paramref name="type"/> is a routed input's
    /// arguments by its inheritance: an input event's, a drag's, or a
    /// mnemonic's.</summary>
    private static bool IsInputArguments(CSharpCompilation compilation, ITypeSymbol type) =>
        new[] { "System.Windows.Input.InputEventArgs", "System.Windows.DragEventArgs", "System.Windows.Input.AccessKeyPressedEventArgs" }
            .Select(compilation.GetTypeByMetadataName)
            .Any(ancestor => ancestor is not null && DerivesFrom(type, ancestor));

    /// <summary>The compilation's own source trees, never a generated
    /// one.</summary>
    private static IEnumerable<SyntaxTree> SourceTrees(CSharpCompilation compilation) =>
        compilation.SyntaxTrees.Where(tree => tree.FilePath.EndsWith(".cs", StringComparison.Ordinal)
            && !tree.FilePath.EndsWith(".g.cs", StringComparison.Ordinal));

    /// <summary>
    /// Every stylus handler in the shell (see
    /// <see cref="NothingInTheShellHandlesTheStylus"/>), bound through
    /// <paramref name="compilation"/> (codex round 1 on CB-38): a <c>+=</c>
    /// to an event whose delegate takes a stylus's arguments; a
    /// registration, which is any call or constructor that takes a
    /// <c>RoutedEvent</c> and a handler (<c>AddHandler</c>,
    /// <c>RegisterClassHandler</c>, an <c>EventSetter</c>), a conditional
    /// call included, whose event is a stylus's by its value, or whose event
    /// does not resolve and whose handler's delegate does not prove it is no
    /// stylus's; an <c>EventSetter</c>'s <c>Event</c> set the same way; a
    /// <c>Stylus.Add…Handler</c> call; an override that takes a stylus's
    /// arguments; and in XAML an attribute or an <c>EventSetter</c> that
    /// attaches a stylus event, or an <c>EventSetter</c> whose event the
    /// census cannot read.
    /// </summary>
    private static List<string> StylusOffenders(
        CSharpCompilation compilation, IEnumerable<(string Name, XElement Root)> xaml, IEnumerable<SyntaxTree>? scanned = null)
    {
        var offenders = new List<string>();
        foreach (SyntaxTree tree in scanned ?? SourceTrees(compilation))
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
            {
                if (StylusUseAt(compilation, model, node) is { } use)
                {
                    offenders.Add($"{Path.GetFileName(tree.FilePath)}:{Line(node)} {use}");
                }
            }
        }

        foreach ((string name, XElement root) in xaml)
        {
            foreach (XElement element in root.DescendantsAndSelf())
            {
                foreach (XAttribute attribute in element.Attributes().Where(attribute =>
                    XamlMemberName(attribute) is { } member && IsStylusEvent(member.Split('.').Last())))
                {
                    offenders.Add($"{name}:{((IXmlLineInfo)attribute).LineNumber} <{element.Name.LocalName} {attribute.Name.LocalName}=\"{attribute.Value}\">");
                }

                if (element.Name.LocalName == "EventSetter")
                {
                    string? routed = XamlSetterEvent(element);
                    if (routed is null || IsStylusEvent(routed))
                    {
                        offenders.Add($"{name}:{((IXmlLineInfo)element).LineNumber} <EventSetter Event=\"{element.Attribute("Event")?.Value}\"> "
                            + (routed is null ? "names an event the census cannot read" : "attaches a stylus event"));
                    }
                }
            }
        }

        return offenders;
    }

    /// <summary>What <paramref name="node"/> does with the stylus, or null:
    /// see <see cref="StylusOffenders"/>.</summary>
    private static string? StylusUseAt(CSharpCompilation compilation, SemanticModel model, SyntaxNode node)
    {
        switch (node)
        {
            case MethodDeclarationSyntax method:
                return model.GetDeclaredSymbol(method) is { IsOverride: true } overriding
                    && overriding.Parameters.Any(parameter => IsStylusArguments(compilation, parameter.Type))
                    ? $"overrides {overriding.Name}"
                    : null;

            case AssignmentExpressionSyntax:
                switch (model.GetOperation(node))
                {
                    case IEventAssignmentOperation { Adds: true, EventReference: IEventReferenceOperation reference }
                        when DelegateArguments(reference.Event.Type) is { } arguments && IsStylusArguments(compilation, arguments):
                        return $"subscribes to {reference.Event.Name}";
                    case ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Property.Name: "Event" } target, Value: var value }
                        when IsNamed(target.Property.ContainingType, "System.Windows.EventSetter"):
                        return Judge(compilation, value, SetterHandler(model, node)) is StylusVerdict.NotStylus
                            ? null
                            : "sets an EventSetter's event to a stylus event, or to one the census cannot resolve";
                    default:
                        return null;
                }

            case InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax:
                {
                    IMethodSymbol? target = null;
                    IEnumerable<IArgumentOperation> arguments = [];
                    switch (model.GetOperation(node))
                    {
                        case IInvocationOperation call:
                            target = call.TargetMethod;
                            arguments = call.Arguments;
                            break;
                        case IObjectCreationOperation creation:
                            target = creation.Constructor;
                            arguments = creation.Arguments;
                            break;
                    }

                    if (target is null || target.Name.StartsWith("Remove", StringComparison.Ordinal))
                    {
                        return null;
                    }

                    if (IsNamed(target.ContainingType, "System.Windows.Input.Stylus")
                        && target.Name.StartsWith("Add", StringComparison.Ordinal)
                        && target.Name.EndsWith("Handler", StringComparison.Ordinal))
                    {
                        return $"registers a stylus handler through Stylus.{target.Name}";
                    }

                    IArgumentOperation? routed = arguments.FirstOrDefault(argument =>
                        argument.Parameter is { } parameter && IsNamed(parameter.Type, "System.Windows.RoutedEvent"));
                    IArgumentOperation? handler = arguments.FirstOrDefault(argument =>
                        argument.Parameter is { } parameter && (IsNamed(parameter.Type, "System.Delegate") || parameter.Type.TypeKind == TypeKind.Delegate));
                    if (routed is null || handler is null)
                    {
                        return null;
                    }

                    return Judge(compilation, routed.Value, handler.Value) switch
                    {
                        StylusVerdict.Stylus => $"registers a stylus handler through {target.ContainingType.Name}.{target.Name}",
                        StylusVerdict.Unresolved => $"registers a handler through {target.ContainingType.Name}.{target.Name} for an event the "
                            + "census cannot resolve, and the handler's delegate does not prove it is no stylus's",
                        _ => null,
                    };
                }

            // Codex round 2 on CB-38: a registration API taken as a method
            // group registers whatever it is later handed, which the census
            // does not follow. The member access is read, not its name, so a
            // group is reported once.
            case MemberAccessExpressionSyntax or IdentifierNameSyntax
                when node.Parent is not MemberAccessExpressionSyntax { Name: var name } || !ReferenceEquals(name, node):
                return model.GetOperation(node) is IMethodReferenceOperation { Method: var referenced } && IsRegistrationApi(referenced)
                    ? $"takes {referenced.ContainingType.Name}.{referenced.Name} as a method group, a registration whose event "
                        + "and handler the census does not follow"
                    : null;

            default:
                return null;
        }
    }

    /// <summary>Whether <paramref name="method"/> registers a routed
    /// handler: a <c>Stylus.Add…Handler</c>, or any method that takes a
    /// <c>RoutedEvent</c> and a handler (<c>AddHandler</c>,
    /// <c>RegisterClassHandler</c>), a removal aside.</summary>
    private static bool IsRegistrationApi(IMethodSymbol method) =>
        !method.Name.StartsWith("Remove", StringComparison.Ordinal)
        && ((IsNamed(method.ContainingType, "System.Windows.Input.Stylus")
                && method.Name.StartsWith("Add", StringComparison.Ordinal)
                && method.Name.EndsWith("Handler", StringComparison.Ordinal))
            || (method.Parameters.Any(parameter => IsNamed(parameter.Type, "System.Windows.RoutedEvent"))
                && method.Parameters.Any(parameter => IsNamed(parameter.Type, "System.Delegate") || parameter.Type.TypeKind == TypeKind.Delegate)));

    private enum StylusVerdict
    {
        NotStylus,
        Stylus,
        Unresolved,
    }

    /// <summary>A registration's verdict: its event by value where it
    /// resolves; otherwise its handler's delegate, which proves no stylus
    /// only when its arguments are neither a stylus's nor a base of
    /// them.</summary>
    private static StylusVerdict Judge(CSharpCompilation compilation, IOperation? routedEvent, IOperation? handler)
    {
        if (RoutedEventsOf(compilation, routedEvent, depth: 0) is { } events)
        {
            return events.Any(routed => typeof(StylusEventArgs).IsAssignableFrom(HandlerArguments(routed)))
                ? StylusVerdict.Stylus
                : StylusVerdict.NotStylus;
        }

        ITypeSymbol? arguments = Unwrap(handler) switch
        {
            IDelegateCreationOperation creation => DelegateArguments(creation.Type),
            { Type: { TypeKind: TypeKind.Delegate } type } => DelegateArguments(type),
            _ => null,
        };
        if (arguments is null)
        {
            return StylusVerdict.Unresolved;
        }

        if (IsStylusArguments(compilation, arguments))
        {
            return StylusVerdict.Stylus;
        }

        // A handler for a base of the stylus's arguments (RoutedEventArgs,
        // InputEventArgs) takes a stylus event as readily as any other.
        return compilation.GetTypeByMetadataName("System.Windows.Input.StylusEventArgs") is { } stylus && DerivesFrom(stylus, arguments)
            ? StylusVerdict.Unresolved
            : StylusVerdict.NotStylus;
    }

    /// <summary>The routed events <paramref name="value"/> can hold, read by
    /// value: a framework field's own value, a shell field's initializer, a
    /// local's every assignment, both arms of a conditional. Null where any
    /// part does not resolve (a parameter, a call, a property).</summary>
    private static List<RoutedEvent>? RoutedEventsOf(CSharpCompilation compilation, IOperation? value, int depth)
    {
        if (depth > 8)
        {
            return null;
        }

        switch (Unwrap(value))
        {
            case IFieldReferenceOperation { Field: var field }:
                if (field.DeclaringSyntaxReferences is [var declared, ..])
                {
                    // A shell field holds its initializer only when it is
                    // readonly and nothing writes it anywhere, its
                    // constructors included (codex round 2 on CB-38).
                    return field.IsReadOnly
                        && declared.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: var initializer }
                        && !WrittenFields(compilation).Contains(field.OriginalDefinition)
                        ? RoutedEventsOf(compilation, ShellCompilation.ModelOf(compilation, initializer.SyntaxTree).GetOperation(initializer), depth + 1)
                        : null;
                }

                if (!field.IsReadOnly && !field.IsConst)
                {
                    return null;
                }

                return Type.GetType($"{MetadataName(field.ContainingType)}, {field.ContainingAssembly.Name}")?
                    .GetField(field.Name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?
                    .GetValue(null) is RoutedEvent routed
                    ? [routed]
                    : null;

            case ILocalReferenceOperation { Local: var local }:
                {
                    if (local.DeclaringSyntaxReferences is not [var localDeclared, ..]
                        || localDeclared.GetSyntax() is not VariableDeclaratorSyntax declarator
                        || declarator.Ancestors().FirstOrDefault(ancestor => ancestor is MemberDeclarationSyntax or LocalFunctionStatementSyntax) is not { } body)
                    {
                        return null;
                    }

                    SemanticModel model = ShellCompilation.ModelOf(compilation, declarator.SyntaxTree);
                    var values = new List<IOperation?>();
                    if (declarator.Initializer is { Value: var initial })
                    {
                        values.Add(model.GetOperation(initial));
                    }

                    foreach (SyntaxNode written in body.DescendantNodes().Where(node =>
                        (node is AssignmentExpressionSyntax assignment && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(assignment.Left).Symbol, local))
                        || (node is ArgumentSyntax { RefKindKeyword.RawKind: not 0 } passed && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(passed.Expression).Symbol, local))))
                    {
                        if (written is not AssignmentExpressionSyntax { Right: var right })
                        {
                            return null;
                        }

                        values.Add(model.GetOperation(right));
                    }

                    var events = new List<RoutedEvent>();
                    foreach (IOperation? held in values)
                    {
                        if (RoutedEventsOf(compilation, held, depth + 1) is not { } some)
                        {
                            return null;
                        }

                        events.AddRange(some);
                    }

                    return events.Count > 0 ? events : null;
                }

            case IConditionalOperation conditional:
                return RoutedEventsOf(compilation, conditional.WhenTrue, depth + 1) is { } whenTrue
                    && RoutedEventsOf(compilation, conditional.WhenFalse, depth + 1) is { } whenFalse
                    ? [.. whenTrue, .. whenFalse]
                    : null;

            default:
                return null;
        }
    }

    /// <summary>Every field a compilation's sources write outside the
    /// field's own initializer: an assignment to it, an object initializer's
    /// member, a <c>ref</c> or <c>out</c> argument. Read once per
    /// compilation.</summary>
    private static HashSet<ISymbol> WrittenFields(CSharpCompilation compilation) =>
        WrittenFieldsByCompilation.GetValue(compilation, static built =>
        {
            var written = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
            foreach (SyntaxTree tree in SourceTrees(built))
            {
                SemanticModel model = ShellCompilation.ModelOf(built, tree);
                foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
                {
                    ExpressionSyntax? target = node switch
                    {
                        AssignmentExpressionSyntax assignment => assignment.Left,
                        ArgumentSyntax { RefKindKeyword.RawKind: not 0 } passed => passed.Expression,
                        _ => null,
                    };
                    if (target is not null && model.GetSymbolInfo(target).Symbol is IFieldSymbol field)
                    {
                        _ = written.Add(field.OriginalDefinition);
                    }
                }
            }

            return written;
        });

    private static readonly ConditionalWeakTable<CSharpCompilation, HashSet<ISymbol>> WrittenFieldsByCompilation = new();

    /// <summary>The handler an <c>EventSetter</c>'s initializer gives beside
    /// its <c>Event</c>, or null.</summary>
    private static IOperation? SetterHandler(SemanticModel model, SyntaxNode eventAssignment) =>
        eventAssignment.Parent is InitializerExpressionSyntax initializer
            ? initializer.Expressions.OfType<AssignmentExpressionSyntax>()
                .Where(assignment => assignment.Left is IdentifierNameSyntax { Identifier.ValueText: "Handler" })
                .Select(assignment => model.GetOperation(assignment.Right))
                .FirstOrDefault()
            : null;

    private static IOperation? Unwrap(IOperation? operation) => operation switch
    {
        IConversionOperation conversion => Unwrap(conversion.Operand),
        IParenthesizedOperation parenthesized => Unwrap(parenthesized.Operand),
        _ => operation,
    };

    /// <summary>The arguments a delegate type's handler takes: its last
    /// parameter's type.</summary>
    private static ITypeSymbol? DelegateArguments(ITypeSymbol? type) =>
        type is INamedTypeSymbol { DelegateInvokeMethod.Parameters: [.., var last] } ? last.Type : null;

    private static Type? HandlerArguments(RoutedEvent routed) =>
        routed.HandlerType.GetMethod("Invoke")?.GetParameters().LastOrDefault()?.ParameterType;

    private static bool IsStylusArguments(CSharpCompilation compilation, ITypeSymbol type) =>
        compilation.GetTypeByMetadataName("System.Windows.Input.StylusEventArgs") is { } stylus && DerivesFrom(type, stylus);

    /// <summary>Whether <paramref name="type"/> is <paramref name="ancestor"/>
    /// or derives from it.</summary>
    private static bool DerivesFrom(ITypeSymbol type, ITypeSymbol ancestor)
    {
        for (ITypeSymbol? at = type; at is not null; at = at.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(at, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNamed(ITypeSymbol? type, string fullName) => type?.ToDisplayString() == fullName;

    /// <summary>A type's name as reflection reads it: namespace, and a
    /// nested type after a <c>+</c>.</summary>
    private static string MetadataName(INamedTypeSymbol type) =>
        type.ContainingType is { } outer
            ? $"{MetadataName(outer)}+{type.MetadataName}"
            : $"{type.ContainingNamespace.ToDisplayString()}.{type.MetadataName}";

    /// <summary>The member a XAML attribute names, read through its xmlns
    /// (codex round 2 on CB-38): with no prefix, or with a prefix bound to
    /// WPF's own namespaces, to a <c>clr-namespace</c>, or to any namespace
    /// the census does not know, its local name (<c>Stylus.StylusUp</c> for
    /// <c>pen:Stylus.StylusUp</c>); null for a namespace declaration and for
    /// the XAML language, markup compatibility, design and XML namespaces,
    /// whose attributes attach no handler.</summary>
    private static string? XamlMemberName(XAttribute attribute) =>
        attribute.IsNamespaceDeclaration || NoMemberNamespaces.Contains(attribute.Name.NamespaceName) ? null : attribute.Name.LocalName;

    private static readonly HashSet<string> NoMemberNamespaces =
    [
        "http://schemas.microsoft.com/winfx/2006/xaml",
        "http://schemas.openxmlformats.org/markup-compatibility/2006",
        "http://schemas.microsoft.com/expression/blend/2008",
        "http://www.w3.org/XML/1998/namespace",
    ];

    /// <summary>An <c>EventSetter</c>'s event as XAML names it, by its last
    /// name (<c>PreviewStylusDown</c>, <c>Stylus.PreviewStylusDown</c>,
    /// <c>{x:Static Stylus.PreviewStylusDownEvent}</c>); null where the
    /// setter gives it no <c>Event</c> attribute the census can read.</summary>
    private static string? XamlSetterEvent(XElement setter)
    {
        if (setter.Attribute("Event")?.Value.Trim() is not { Length: > 0 } written)
        {
            return null;
        }

        string last = written.Trim('{', '}').Split([' ', '.', ':'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        return last.EndsWith("Event", StringComparison.Ordinal) && !KnownEventNames.Value.Contains(last) ? last[..^"Event".Length] : last;
    }

    /// <summary>Whether <paramref name="name"/> names a routed event whose
    /// arguments are a stylus's (<c>StylusEventArgs</c> and its kin).</summary>
    private static bool IsStylusEvent(string name) => StylusEventNames.Value.Contains(name);

    /// <summary>The names of the routed events whose arguments are a
    /// stylus's.</summary>
    private static readonly Lazy<HashSet<string>> StylusEventNames = new(() =>
        new HashSet<string>(
            RegisteredEvents().Where(routed => typeof(StylusEventArgs).IsAssignableFrom(HandlerArguments(routed))).Select(routed => routed.Name),
            StringComparer.Ordinal));
    /// <summary>
    /// Event setters that listen past a handled input (codex round 1 on
    /// CB-38). A style's setter adds its handler to the element it styles,
    /// after the element's own handlers, and the window's admission runs on
    /// the window ahead of every element under it, so a setter never sees
    /// an input the admission took, unless it sets <c>HandledEventsToo</c>:
    /// then it acts under the seal, a touch's and a drop's events among the
    /// rest. In XAML, an <c>EventSetter</c> with
    /// <c>HandledEventsToo="True"</c> whose event carries input or cannot be
    /// read; in code, a <c>HandledEventsToo</c> set to anything but false on
    /// an <c>EventSetter</c> whose event, by its value, carries input or does
    /// not resolve, and any write to a setter's <c>Event</c>, <c>Handler</c>
    /// or <c>HandledEventsToo</c> after its construction (codex round 2).
    /// </summary>
    private static List<string> PastHandledSetterOffenders(
        CSharpCompilation compilation, IEnumerable<(string Name, XElement Root)> xaml, IEnumerable<SyntaxTree>? scanned = null)
    {
        var offenders = new List<string>();
        foreach (SyntaxTree tree in scanned ?? SourceTrees(compilation))
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            foreach (AssignmentExpressionSyntax assignment in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                // Codex round 2 on CB-38: a setter's Event, Handler or
                // HandledEventsToo written anywhere but its own object
                // initializer is a write the census does not follow.
                if (model.GetOperation(assignment) is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Property.Name: "Event" or "Handler" or "HandledEventsToo" } written }
                    && IsNamed(written.Property.ContainingType, "System.Windows.EventSetter")
                    && assignment.Parent is not InitializerExpressionSyntax { Parent: BaseObjectCreationExpressionSyntax })
                {
                    offenders.Add($"{Path.GetFileName(tree.FilePath)}:{Line(assignment)} writes an EventSetter's {written.Property.Name} "
                        + "after its construction, which the census does not follow");
                    continue;
                }

                if (model.GetOperation(assignment) is not ISimpleAssignmentOperation
                    {
                        Target: IPropertyReferenceOperation { Property.Name: "HandledEventsToo" } target,
                        Value: var value,
                    }
                    || !IsNamed(target.Property.ContainingType, "System.Windows.EventSetter")
                    || Unwrap(value) is ILiteralOperation { ConstantValue: { HasValue: true, Value: false } })
                {
                    continue;
                }

                if (RoutedEventsOf(compilation, SetterEvent(model, assignment), depth: 0) is not { } events || events.Any(CarriesInput))
                {
                    offenders.Add($"{Path.GetFileName(tree.FilePath)}:{Line(assignment)} an EventSetter listens past handled to an "
                        + "input event, or to one the census cannot resolve");
                }
            }
        }

        foreach ((string name, XElement root) in xaml)
        {
            foreach (XElement setter in root.DescendantsAndSelf().Where(element => element.Name.LocalName == "EventSetter"
                && string.Equals(element.Attribute("HandledEventsToo")?.Value.Trim(), "True", StringComparison.OrdinalIgnoreCase)))
            {
                string? routed = XamlSetterEvent(setter);
                if (routed is null || !KnownEventNames.Value.Contains(routed) || InputEventNames.Value.Contains(routed))
                {
                    offenders.Add($"{name}:{((IXmlLineInfo)setter).LineNumber} <EventSetter Event=\"{setter.Attribute("Event")?.Value}\" "
                        + "HandledEventsToo=\"True\"> listens past handled to an input event, or to one the census cannot read");
                }
            }
        }

        return offenders;
    }

    /// <summary>The event an <c>EventSetter</c> is given beside a member
    /// <paramref name="assignment"/> in its initializer, or by its
    /// constructor; null where neither gives one.</summary>
    private static IOperation? SetterEvent(SemanticModel model, AssignmentExpressionSyntax assignment)
    {
        if (assignment.Parent is not InitializerExpressionSyntax initializer)
        {
            return null;
        }

        if (initializer.Expressions.OfType<AssignmentExpressionSyntax>()
            .FirstOrDefault(sibling => sibling.Left is IdentifierNameSyntax { Identifier.ValueText: "Event" }) is { } named)
        {
            return model.GetOperation(named.Right);
        }

        return initializer.Parent is BaseObjectCreationExpressionSyntax creation
            && model.GetOperation(creation) is IObjectCreationOperation built
            ? built.Arguments.FirstOrDefault(argument => argument.Parameter is { } parameter && IsNamed(parameter.Type, "System.Windows.RoutedEvent"))?.Value
            : null;
    }

    /// <summary>Whether a routed event's arguments carry input: an input
    /// event's, a drag's, or a mnemonic's.</summary>
    private static bool CarriesInput(RoutedEvent routed) =>
        HandlerArguments(routed) is { } arguments
        && (typeof(InputEventArgs).IsAssignableFrom(arguments)
            || typeof(DragEventArgs).IsAssignableFrom(arguments)
            || arguments == typeof(AccessKeyPressedEventArgs));

    /// <summary>The names of every routed event registered once the input
    /// and framework classes have registered theirs.</summary>
    private static readonly Lazy<HashSet<string>> KnownEventNames = new(() =>
        new HashSet<string>(RegisteredEvents().Select(routed => routed.Name), StringComparer.Ordinal));

    /// <summary>The names of the routed events whose arguments carry
    /// input.</summary>
    private static readonly Lazy<HashSet<string>> InputEventNames = new(() =>
        new HashSet<string>(RegisteredEvents().Where(CarriesInput).Select(routed => routed.Name), StringComparer.Ordinal));

    /// <summary>Every routed event WPF has registered, once the classes
    /// that own the events the census names have run their type
    /// initializers. A class registers its events only as it initializes, so
    /// without these the cached names hold whatever the facts run before
    /// had touched: the PR's merge judge (m1) found that a run of the XAML
    /// setter rows ahead of
    /// <see cref="ASetterPastHandledForAnEventThatCarriesNoInputPasses"/>
    /// left <c>Loaded</c> out, and the fact failed.</summary>
    private static RoutedEvent[] RegisteredEvents()
    {
        foreach (Type owner in new[]
        {
            typeof(Stylus), typeof(Touch), typeof(DragDrop), typeof(UIElement), typeof(ContentElement),
            typeof(FrameworkElement), typeof(FrameworkContentElement), typeof(System.Windows.Controls.Control),
        })
        {
            RuntimeHelpers.RunClassConstructor(owner.TypeHandle);
        }

        return EventManager.GetRoutedEvents();
    }

    /// <summary>#2180: the events WPF raises when it reads a still pointer again, ahead of the
    /// window's admission, by name: a move and its preview, an enter, a leave and a cursor
    /// query.</summary>
    private static readonly string[] PointerReadEvents = ["PreviewMouseMove", "MouseMove", "MouseEnter", "MouseLeave", "QueryCursor"];

    /// <summary>The routed events WPF raises as a mouse's or a stylus's capture moves, by
    /// name: each one gained and lost. WPF moves a capture itself, outside any input the seal
    /// admits, and then reads the pointer again. A handler takes a MouseEventArgs for the
    /// mouse's and a StylusEventArgs for the stylus's.</summary>
    private static readonly string[] PointerCaptureEvents = ["GotMouseCapture", "LostMouseCapture", "GotStylusCapture", "LostStylusCapture"];

    /// <summary>The same capture events by value.</summary>
    private static readonly RoutedEvent[] PointerCaptureRoutedEvents =
        [Mouse.GotMouseCaptureEvent, Mouse.LostMouseCaptureEvent, Stylus.GotStylusCaptureEvent, Stylus.LostStylusCaptureEvent];

    /// <summary>Every routed event whose handler the census reads, by name: the five a read
    /// raises and the four capture events. An override is named for one, and Mouse's or
    /// Stylus's attached registration is named for one.</summary>
    private static readonly string[] PointerRoutedEvents = [.. PointerReadEvents, .. PointerCaptureEvents];

    /// <summary>The same routed events by value, for a registration that names one.</summary>
    private static readonly RoutedEvent[] PointerReadRoutedEvents =
        [Mouse.PreviewMouseMoveEvent, Mouse.MouseMoveEvent, Mouse.MouseEnterEvent, Mouse.MouseLeaveEvent, Mouse.QueryCursorEvent, .. PointerCaptureRoutedEvents];

    /// <summary>The changes UIElement, ContentElement and UIElement3D raise, with a
    /// DependencyPropertyChangedEventArgs, as a mouse or a stylus is read again: what it is
    /// directly over, and what holds its capture or holds it within. The same read makes the
    /// directly-over change, and WPF raises a capture change itself, outside any input the seal
    /// admits, then reads the pointer again. They are CLR events, not routed ones, so no
    /// registration, setter or attached registration names them; a subscription, an override
    /// of the element's virtual and a XAML attribute do.</summary>
    private static readonly string[] PointerChangeEvents =
    [
        "IsMouseDirectlyOverChanged", "IsMouseCapturedChanged", "IsMouseCaptureWithinChanged",
        "IsStylusDirectlyOverChanged", "IsStylusCapturedChanged", "IsStylusCaptureWithinChanged",
    ];

    /// <summary>The events a subscription or a XAML attribute may name for them: the routed
    /// ones (<see cref="PointerRoutedEvents"/>), and the changes
    /// (<see cref="PointerChangeEvents"/>).</summary>
    private static readonly string[] PointerReadClrEvents = [.. PointerRoutedEvents, .. PointerChangeEvents];

    /// <summary>How deep the pointer handlers' walk reads: the handler is 0, and what it calls,
    /// a property's accessors included, is 1. One call deep covers the hold's pointer read
    /// (#2096); a second would read the editor's citation code, whose
    /// sentences and focus request its hover turns off with arguments a walk does not
    /// read. What lies past it is neither read nor reported: the depth stays at 1, and
    /// #2180 stays open for a reviewed-handler table.</summary>
    private const int PointerHandlerWalkDepth = 1;

    /// <summary>What the pointer handlers' walk refuses, said with each offender.</summary>
    private const string PointerHandlerRule =
        "a handler WPF runs for a pointer it reads again, ahead of the seal's admission, moves no keys, runs no command and speaks nothing (#2180)";

    /// <summary>
    /// Every mouse move, enter, leave and cursor-query handler in <paramref name="compilation"/>'s
    /// sources and in <paramref name="xaml"/>, every handler of a mouse's or a stylus's capture
    /// gained or lost (<see cref="PointerCaptureEvents"/>), and every handler of a change a
    /// pointer's read makes (<see cref="PointerChangeEvents"/>), each walked with what it calls
    /// (<see cref="PointerHandlerWalkDepth"/>) for a focus move, a command or a sentence
    /// (<see cref="PresentationEffect"/>). A handler is an override of the event's virtual,
    /// known by its name and its own argument type (a MouseEventArgs or a StylusEventArgs, or
    /// a change's DependencyPropertyChangedEventArgs), a
    /// subscription, a registration that names the event (AddHandler, an EventSetter built or
    /// initialized in code) or Mouse's or Stylus's attached registration, and in XAML an
    /// attribute or an EventSetter, read through the file's x:Class. What the census cannot read, it
    /// refuses: a delegate held in a variable, a method it cannot find, and a method
    /// group on an interface, abstract or virtual member, whose body is chosen where the
    /// handler runs (<see cref="DispatchesAtRunTime"/>), are offenders, and so is a
    /// registration whose event it cannot resolve, under a handler that could take one of
    /// these events. Each handler is read through the presentation's
    /// <see cref="Follow"/>, a source constructor it calls among its callees, read with the
    /// instance initializers that run under it (<see cref="InstanceInitializers"/>). Listed
    /// names each handler found.
    /// </summary>
    private static (List<string> Offenders, List<string> Listed) PointerHandlerOffenders(
        CSharpCompilation compilation, IEnumerable<(string Name, XElement Root)> xaml, IEnumerable<SyntaxTree>? scanned = null)
    {
        var offenders = new List<string>();
        var listed = new List<string>();
        var walk = new PresentationWalk(compilation, offenders, PointerHandlerWalkDepth, PointerHandlerRule, readsConstructors: true);
        void Walk(string where, SyntaxNode[] handlers)
        {
            listed.Add(where);
            if (handlers.Length == 0)
            {
                offenders.Add($"{where}: a handler or an event the census cannot read, so what runs under a pointer's read is not judged");
            }

            foreach (SyntaxNode handler in handlers)
            {
                walk.Visited.Clear();
                walk.CutOff.Clear();
                Follow(walk, handler, 0, where);
            }
        }

        foreach (SyntaxTree tree in scanned ?? SourceTrees(compilation))
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            foreach (SyntaxNode node in tree.GetRoot().DescendantNodes())
            {
                if (PointerHandlerAt(compilation, model, node) is { } found)
                {
                    Walk($"{Path.GetFileName(tree.FilePath)}:{Line(node)} {found.Event}", found.Handlers);
                }
            }
        }

        foreach ((string name, XElement root) in xaml)
        {
            INamedTypeSymbol? owner = (string?)root.Attribute(XName.Get("Class", "http://schemas.microsoft.com/winfx/2006/xaml")) is { } type
                ? compilation.GetTypeByMetadataName(type)
                : null;
            foreach (XElement element in root.DescendantsAndSelf())
            {
                List<(string Event, string Handler)> attached = [.. element.Attributes()
                    .Where(attribute => XamlMemberName(attribute) is { } member && PointerReadClrEvents.Contains(member.Split('.').Last()))
                    .Select(attribute => (attribute.Name.LocalName.Split('.').Last(), attribute.Value))];
                if (element.Name.LocalName == "EventSetter" && XamlSetterEvent(element) is { } routed && PointerReadClrEvents.Contains(routed))
                {
                    attached.Add((routed, element.Attribute("Handler")?.Value ?? string.Empty));
                }

                foreach ((string routedName, string handler) in attached)
                {
                    IMethodSymbol[] methods = owner is null ? [] : [.. owner.GetMembers(handler).OfType<IMethodSymbol>()];
                    SyntaxNode[] bodies = methods.Any(DispatchesAtRunTime)
                        ? []
                        : [.. methods.SelectMany(method => method.DeclaringSyntaxReferences).Select(reference => reference.GetSyntax())];
                    Walk($"{name}:{((IXmlLineInfo)element).LineNumber} {routedName}", bodies);
                }
            }
        }

        return (offenders, listed);
    }

    /// <summary>The pointer-read handler <paramref name="node"/> declares or registers, with the
    /// event it names and the bodies the census walks (none where it cannot read them), or
    /// null: see <see cref="PointerHandlerOffenders"/>.</summary>
    private static (string Event, SyntaxNode[] Handlers)? PointerHandlerAt(CSharpCompilation compilation, SemanticModel model, SyntaxNode node)
    {
        switch (node)
        {
            case MethodDeclarationSyntax method:
                return model.GetDeclaredSymbol(method) is { IsOverride: true, Parameters: [{ Type: var parameterType }] } overriding
                    && ((PointerRoutedEvents.Any(routed => overriding.Name == "On" + routed)
                            && ((compilation.GetTypeByMetadataName("System.Windows.Input.MouseEventArgs") is { } mouse
                                    && DerivesFrom(parameterType, mouse))
                                || IsStylusArguments(compilation, parameterType)))
                        || (PointerChangeEvents.Any(changed => overriding.Name == "On" + changed)
                            && IsNamed(parameterType, "System.Windows.DependencyPropertyChangedEventArgs")))
                    ? (overriding.Name, [method])
                    : null;

            case AssignmentExpressionSyntax:
                switch (model.GetOperation(node))
                {
                    case IEventAssignmentOperation { Adds: true, EventReference: IEventReferenceOperation reference } subscription
                        when PointerReadClrEvents.Contains(reference.Event.Name)
                            && reference.Event.ContainingNamespace?.ToDisplayString().StartsWith("System.Windows", StringComparison.Ordinal) == true:
                        return (reference.Event.Name, HandlerBodies(subscription.HandlerValue));
                    case ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Property.Name: "Event" } target, Value: var value }
                        when IsNamed(target.Property.ContainingType, "System.Windows.EventSetter"):
                        return PointerRegistration(compilation, value, SetterHandler(model, node));
                    default:
                        return null;
                }

            case InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax:
                {
                    IMethodSymbol? target = null;
                    IEnumerable<IArgumentOperation> arguments = [];
                    switch (model.GetOperation(node))
                    {
                        case IInvocationOperation call:
                            target = call.TargetMethod;
                            arguments = call.Arguments;
                            break;
                        case IObjectCreationOperation creation:
                            target = creation.Constructor;
                            arguments = creation.Arguments;
                            break;
                    }

                    if (target is null || target.Name.StartsWith("Remove", StringComparison.Ordinal))
                    {
                        return null;
                    }

                    string registers = target.Name;
                    IArgumentOperation? handler = arguments.FirstOrDefault(argument =>
                        argument.Parameter is { } parameter && (IsNamed(parameter.Type, "System.Delegate") || parameter.Type.TypeKind == TypeKind.Delegate));
                    if ((IsNamed(target.ContainingType, "System.Windows.Input.Mouse") || IsNamed(target.ContainingType, "System.Windows.Input.Stylus"))
                        && PointerRoutedEvents.FirstOrDefault(routed => registers == $"Add{routed}Handler") is { } attachedEvent)
                    {
                        return (attachedEvent, HandlerBodies(handler?.Value));
                    }

                    IArgumentOperation? routedEvent = arguments.FirstOrDefault(argument =>
                        argument.Parameter is { } parameter && IsNamed(parameter.Type, "System.Windows.RoutedEvent"));
                    return routedEvent is null || handler is null ? null : PointerRegistration(compilation, routedEvent.Value, handler.Value);
                }

            default:
                return null;
        }
    }

    /// <summary>A registration's pointer-read event and its handler's bodies, by the event's
    /// value where it resolves. Where it does not, a handler whose delegate could take one of
    /// these events (a mouse's, a cursor query's, a stylus's, any routed event's, or one the
    /// census cannot type) is listed with no bodies, so it is refused.</summary>
    private static (string Event, SyntaxNode[] Handlers)? PointerRegistration(CSharpCompilation compilation, IOperation? routedEvent, IOperation? handler)
    {
        if (RoutedEventsOf(compilation, routedEvent, depth: 0) is { } events)
        {
            return events.FirstOrDefault(routed => PointerReadRoutedEvents.Contains(routed)) is { } read
                ? (read.Name, HandlerBodies(handler))
                : null;
        }

        return Unwrap(handler)?.Type is not INamedTypeSymbol { TypeKind: TypeKind.Delegate } type
            || type.ToDisplayString() is "System.Windows.Input.MouseEventHandler" or "System.Windows.Input.QueryCursorEventHandler"
                or "System.Windows.Input.StylusEventHandler" or "System.Windows.RoutedEventHandler"
            ? ("an event the census cannot resolve", [])
            : null;
    }

    /// <summary>The bodies a handler's value runs: a lambda's, or the declarations of the
    /// method a method group names; none for anything else, a delegate held in a variable or a
    /// field and a delegate a call returns among them, and a method group on an interface, abstract or virtual member
    /// (the census does not look for the implementations).</summary>
    private static SyntaxNode[] HandlerBodies(IOperation? handler) => Unwrap(handler) switch
    {
        IDelegateCreationOperation creation => HandlerBodies(creation.Target),
        IAnonymousFunctionOperation lambda => [lambda.Syntax],
        IMethodReferenceOperation { IsVirtual: true, Method: var dispatched } when DispatchesAtRunTime(dispatched) => [],
        IMethodReferenceOperation { Method: var method } =>
            [.. method.OriginalDefinition.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
                .Where(declaration => declaration is MethodDeclarationSyntax or LocalFunctionStatementSyntax)],
        _ => [],
    };

    /// <summary>Whether a delegate to <paramref name="method"/> runs a body chosen where it
    /// runs rather than the one declared here: an interface's or an abstract member, or a
    /// virtual one or an override that neither it nor its type seals.</summary>
    private static bool DispatchesAtRunTime(IMethodSymbol method) =>
        (method.IsAbstract || method.IsVirtual || method.IsOverride) && !method.IsSealed && !method.ContainingType.IsSealed;

    /// <summary>Plan 47 CB-46, PR 46-17b (#2218): the file that holds the window's
    /// access-key gate.</summary>
    private const string AccessKeyGateFile = "MainWindow.Seal.cs";

    /// <summary>The window's access-key gate and the helper it asks, normalized: the seal
    /// first, then a key press whose candidate, or the target it was given, lies outside the
    /// topmost sheet or overlay. A popup opened inside the surface is inside it, through its
    /// root's logical parent.</summary>
    private static readonly Dictionary<string, string> AccessKeyGateBodies = new()
    {
        ["Window_AccessKeyPressed"] = "{if(SealTakes(e)){e.Target=null;}elseif(IsBehindTheTopmostSurface(e)){e.Target=null;}}",
        ["IsBehindTheTopmostSurface"] = "e.Keyisnotnull&&OpenModalSurfaceis{}top&&IsASheetOrAnOverlay(top)"
            + "&&!(_openingLandings.TryGetValue(top,outOpeningLanding?opening)"
            + "&&e.OriginalSourceisDependencyObjectcandidate&&IsWithin(candidate,opening.Surface)"
            + "&&(e.Targetisnull||IsWithin(e.Target,opening.Surface)))",
    };

    /// <summary>Each member of <see cref="AccessKeyGateBodies"/> declared once in
    /// <paramref name="root"/>, with exactly its reviewed body; else an offender.</summary>
    private static List<string> AccessKeyGateOffenders(CompilationUnitSyntax root)
    {
        var offenders = new List<string>();
        foreach ((string name, string expected) in AccessKeyGateBodies)
        {
            MethodDeclarationSyntax[] declared = [.. root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.ValueText == name)];
            SyntaxNode? body = declared is [{ } only] ? (SyntaxNode?)only.Body ?? only.ExpressionBody?.Expression : null;
            if (body is null || CSharpSource.Normalize(body) != expected)
            {
                offenders.Add($"{AccessKeyGateFile}: {name} is {(declared.Length == 1 ? "not exactly its reviewed body" : $"declared {declared.Length} times")}, "
                    + "so the gate may let a key press reach a control behind a sheet or refuse one inside it");
            }
        }

        return offenders;
    }

    /// <summary>Plan 47 CB-46, PR 46-17b (#2218): the root a sheet or an overlay records
    /// for its opening landing, which the access-key gate admits candidates within: the
    /// element <c>MainWindow.xaml</c> names for the surface, <c>&lt;surface&gt;Overlay</c>,
    /// but for the two overlays whose elements carry other names.</summary>
    private static string OpeningLandingRootOf(string surface) => surface switch
    {
        nameof(ModalSurface.QuickOpen) => "QuickSwitcherOverlay",
        nameof(ModalSurface.SearchOverlay) => "SearchOverlay",
        _ => surface + "Overlay",
    };

    /// <summary>The one-stop forwarder, and the call it makes, normalized.</summary>
    private const string OpeningLandingForwarder = "FocusWhenReady";

    private const string OpeningLandingForward = "LandInOpeningSurface(which,surface,stop,stop.Focus,stillOpen)";

    /// <summary><c>IsASheetOrAnOverlay</c>'s body, normalized: every surface but the
    /// editor popover.</summary>
    private const string SheetOrOverlayBody = "topmostis{}surface&&surface!=ModalSurface.EditorPopover";

    /// <summary>Each sheet and overlay records its opening landing once, with
    /// <see cref="OpeningLandingRootOf"/> as its root, an element
    /// <paramref name="windowNames"/> holds; the forwarder passes its own root on; the
    /// registration is the one write to <c>_openingLandings</c> and stores its own
    /// <c>surface</c> parameter unchanged; and <c>IsASheetOrAnOverlay</c> is declared once
    /// with <see cref="SheetOrOverlayBody"/>. Else an offender.</summary>
    private static List<string> OpeningLandingRootOffenders(IEnumerable<Unit> shell, IReadOnlySet<string> windowNames)
    {
        var offenders = new List<string>();
        Dictionary<string, int> recorded = Enum.GetNames<ModalSurface>()
            .Where(name => name != nameof(ModalSurface.EditorPopover))
            .ToDictionary(name => name, _ => 0);
        int stores = 0;
        int sheetOrOverlay = 0;
        foreach (Unit unit in shell)
        {
            foreach (InvocationExpressionSyntax call in unit.Root.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(call => call.Expression is IdentifierNameSyntax { Identifier.ValueText: "LandInOpeningSurface" or OpeningLandingForwarder }))
            {
                if (call.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText == OpeningLandingForwarder)
                {
                    if (CSharpSource.Normalize(call) != OpeningLandingForward)
                    {
                        offenders.Add($"{unit.Name}:{Line(call)}: {OpeningLandingForwarder} does not pass its own surface and root on unchanged");
                    }

                    continue;
                }

                SeparatedSyntaxList<ArgumentSyntax> arguments = call.ArgumentList.Arguments;
                string? surface = arguments.Count >= 2
                    && arguments[0].NameColon is null
                    && arguments[0].Expression is MemberAccessExpressionSyntax
                    {
                        Expression: IdentifierNameSyntax { Identifier.ValueText: nameof(ModalSurface) },
                    } access
                        ? access.Name.Identifier.ValueText
                        : null;
                if (surface is null || !recorded.ContainsKey(surface))
                {
                    offenders.Add($"{unit.Name}:{Line(call)}: an opening landing names no sheet or overlay as its first argument");
                    continue;
                }

                recorded[surface]++;
                string root = OpeningLandingRootOf(surface);
                if (arguments[1].NameColon is not null
                    || arguments[1].Expression is not IdentifierNameSyntax passed
                    || passed.Identifier.ValueText != root)
                {
                    offenders.Add($"{unit.Name}:{Line(call)}: {surface}'s opening landing records {arguments[1].Expression} as its root, "
                        + $"not {root}, so the access-key gate would judge its candidates against another element");
                }
            }

            foreach (AssignmentExpressionSyntax write in unit.Root.DescendantNodes()
                .OfType<AssignmentExpressionSyntax>()
                .Where(write => write.Left is ElementAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "_openingLandings" } }))
            {
                stores++;
                MethodDeclarationSyntax? method = write.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                SeparatedSyntaxList<ParameterSyntax>? parameters = method?.ParameterList.Parameters;
                SeparatedSyntaxList<ArgumentSyntax>? stored = (write.Right as BaseObjectCreationExpressionSyntax)?.ArgumentList?.Arguments;
                bool storesItsOwnRoot = method is { Identifier.ValueText: "LandInOpeningSurface" }
                    && parameters is { Count: >= 2 } named
                    && named[0].Identifier.ValueText == "which"
                    && named[1].Identifier.ValueText == "surface"
                    && CSharpSource.Normalize(write.Left) == "_openingLandings[which]"
                    && stored is { Count: >= 1 } values
                    && values[0].NameColon is null
                    && values[0].Expression is IdentifierNameSyntax { Identifier.ValueText: "surface" }
                    && !method.DescendantNodes().OfType<AssignmentExpressionSyntax>()
                        .Any(other => other.Left is IdentifierNameSyntax { Identifier.ValueText: "surface" });
                if (!storesItsOwnRoot)
                {
                    offenders.Add($"{unit.Name}:{Line(write)}: a write to _openingLandings that is not LandInOpeningSurface storing its own surface");
                }
            }

            foreach (InvocationExpressionSyntax add in unit.Root.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(call => call.Expression is MemberAccessExpressionSyntax
                {
                    Expression: IdentifierNameSyntax { Identifier.ValueText: "_openingLandings" },
                    Name.Identifier.ValueText: "Add" or "TryAdd",
                }))
            {
                offenders.Add($"{unit.Name}:{Line(add)}: _openingLandings is written outside LandInOpeningSurface");
            }

            foreach (MethodDeclarationSyntax method in unit.Root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.ValueText == "IsASheetOrAnOverlay"))
            {
                sheetOrOverlay++;
                if (method.ExpressionBody is null || CSharpSource.Normalize(method.ExpressionBody.Expression) != SheetOrOverlayBody)
                {
                    offenders.Add($"{unit.Name}:{Line(method)}: IsASheetOrAnOverlay is not every surface but the editor popover");
                }
            }
        }

        foreach ((string surface, int count) in recorded)
        {
            if (count != 1)
            {
                offenders.Add($"{surface} records its opening landing {count} time(s), not once");
            }

            if (!windowNames.Contains(OpeningLandingRootOf(surface)))
            {
                offenders.Add($"MainWindow.xaml names no element {OpeningLandingRootOf(surface)}, {surface}'s root");
            }
        }

        if (stores != 1)
        {
            offenders.Add($"_openingLandings is written {stores} time(s), not once, in LandInOpeningSurface");
        }

        if (sheetOrOverlay != 1)
        {
            offenders.Add($"IsASheetOrAnOverlay is declared {sheetOrOverlay} time(s), not once");
        }

        return offenders;
    }

    /// <summary>The names <c>MainWindow.xaml</c> gives its elements.</summary>
    private static HashSet<string> WindowXamlNames()
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement window = ShellXaml().Single(file => file.Name == "MainWindow.xaml").Root;
        return [.. window.DescendantsAndSelf().Select(element => (string?)element.Attribute(x + "Name")).OfType<string>()];
    }

    /// <summary>The owned-window guard.</summary>
    private const string OwnedWindowGuardFile = "ShellSeal.cs";

    private static readonly Dictionary<string, string> OwnedWindowGuardBodies = new()
    {
        ["ShellOf"] = "Window.GetWindow(element)switch{MainWindowshell=>shell,"
            + "WindowwindowwhenAdmittedWindows.TryGetValue(window,out_)=>window.OwnerasMainWindow,_=>null,}",
        ["Take"] = "_=TakesFor((Window)sender!,e)",
        ["TakeAccessKey"] = "{if(TakesFor((Window)sender,e)){e.Target=null;}}",
        ["TakesFor"] = "ShellOf(owned)?.SealTakes(input,inTheShellsWindow:false)??false",
    };

    /// <summary>
    /// The owned-window guard's shape, and every window the shell owns: see
    /// <see cref="TheOwnedWindowGuardHoldsEveryRouteTheShellsWindowHolds"/>.
    /// Bound through <paramref name="compilation"/>, so an <c>Owner</c>
    /// assignment is a <c>Window</c>'s, not another type's property of that
    /// name.
    /// </summary>
    private static List<string> OwnedWindowOffenders(CSharpCompilation compilation)
    {
        var offenders = new List<string>();
        SyntaxTree guard = compilation.SyntaxTrees.Single(tree => Path.GetFileName(tree.FilePath) == OwnedWindowGuardFile);
        var guardRoot = (CompilationUnitSyntax)guard.GetRoot();
        MethodDeclarationSyntax Method(string name) => guardRoot.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(method => method.Identifier.ValueText == name);

        foreach ((string name, string expected) in OwnedWindowGuardBodies)
        {
            MethodDeclarationSyntax[] declared = guardRoot.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.ValueText == name)
                .ToArray();
            string actual = declared switch
            {
                [{ ExpressionBody: { } arrow }] => CSharpSource.Normalize(arrow.Expression),
                [{ Body: { } body }] => CSharpSource.Normalize(body),
                _ => "(not one method)",
            };
            if (actual != expected)
            {
                offenders.Add($"{OwnedWindowGuardFile}: {name} is not exactly its reviewed text — it is {actual}");
            }
        }

        MethodDeclarationSyntax admit = Method("Admit");
        string[] subscribed = admit.DescendantNodes()
            .OfType<AssignmentExpressionSyntax>()
            .Where(assignment => assignment.IsKind(SyntaxKind.AddAssignmentExpression))
            .Select(assignment => (CSharpSource.Normalize(assignment.Left), CSharpSource.Normalize(assignment.Right)))
            .Select(pair => pair.Item2 == "Take" && pair.Item1.StartsWith("owned.", StringComparison.Ordinal)
                ? pair.Item1["owned.".Length..]
                : $"{pair.Item1}+={pair.Item2}")
            .ToArray();
        if (!subscribed.OrderBy(route => route, StringComparer.Ordinal).SequenceEqual(RequiredGates.OrderBy(route => route, StringComparer.Ordinal)))
        {
            offenders.Add($"{OwnedWindowGuardFile}: Admit subscribes [{string.Join(", ", subscribed)}] — exactly "
                + $"[{string.Join(", ", RequiredGates)}], each to Take, the shell's own window's routes");
        }

        string[] accessKeys = admit.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation => CSharpSource.Normalize(invocation.Expression) == "owned.AddHandler")
            .Select(invocation => CSharpSource.Normalize(invocation.ArgumentList))
            .ToArray();
        if (accessKeys is not ["(AccessKeyManager.AccessKeyPressedEvent,newAccessKeyPressedEventHandler(TakeAccessKey),true)"])
        {
            offenders.Add($"{OwnedWindowGuardFile}: Admit's access-key gate is not exactly one past-handled registration to TakeAccessKey");
        }

        foreach (InvocationExpressionSyntax write in guardRoot.DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation => invocation.Expression is MemberAccessExpressionSyntax
            {
                Expression: IdentifierNameSyntax { Identifier.ValueText: "AdmittedWindows" },
                Name.Identifier.ValueText: not "TryGetValue",
            }))
        {
            if (!ReferenceEquals(write.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault(), admit))
            {
                offenders.Add($"{OwnedWindowGuardFile}:{Line(write)} writes AdmittedWindows outside Admit");
            }
        }

        // Every window the shell shows: a modeless one (the shell's own
        // window aside) admitted first, in the method that shows it; a modal
        // one never. Show and ShowDialog are bound through IOperation, so a
        // conditional call and a method group are seen; a window the census
        // cannot trace to a local or field admitted beside its Show is an
        // offender, not a pass (WB-15 red team).
        foreach (SyntaxTree tree in compilation.SyntaxTrees.Where(tree => tree.FilePath.EndsWith(".cs", StringComparison.Ordinal)
            && !tree.FilePath.EndsWith(".g.cs", StringComparison.Ordinal)))
        {
            SemanticModel model = ShellCompilation.ModelOf(compilation, tree);
            foreach (ExpressionSyntax node in tree.GetRoot().DescendantNodes().OfType<ExpressionSyntax>().Where(node =>
                (node is InvocationExpressionSyntax || (node is MemberAccessExpressionSyntax && node.Parent is not InvocationExpressionSyntax))
                && (ShellCompilation.CanName(node, "Show") || ShellCompilation.CanName(node, "ShowDialog"))))
            {
                (IMethodSymbol? shown, IOperation? receiver) = model.GetOperation(node) switch
                {
                    IInvocationOperation call => (call.TargetMethod, call.Instance),
                    IMethodReferenceOperation reference => (reference.Method, reference.Instance),
                    _ => (null, null),
                };
                if (shown is not { Name: "Show" or "ShowDialog", Parameters.Length: 0 } || !IsWindow(shown.ContainingType))
                {
                    continue;
                }

                if (receiver is IConditionalAccessInstanceOperation)
                {
                    IOperation? up = receiver.Parent;
                    while (up is not null and not IConditionalAccessOperation)
                    {
                        up = up.Parent;
                    }

                    receiver = (up as IConditionalAccessOperation)?.Operation;
                }

                if (receiver?.Type is { } receiverType && IsMainWindow(receiverType))
                {
                    continue;
                }

                SyntaxNode? method = node.Ancestors().FirstOrDefault(ancestor => ancestor is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax);
                ISymbol? window = receiver switch
                {
                    ILocalReferenceOperation local => local.Local,
                    IFieldReferenceOperation field => field.Field,
                    _ => null,
                };
                string where = $"{Path.GetFileName(tree.FilePath)}:{Line(node)} {shown.Name}";
                if (window is null || method is null)
                {
                    offenders.Add($"{where}: the census cannot trace the window shown here to a local or field, so it "
                        + "cannot see that the seal holds in it — show it from the method that builds and admits it");
                    continue;
                }

                InvocationExpressionSyntax[] admits = method.DescendantNodes()
                    .OfType<InvocationExpressionSyntax>()
                    .Where(invocation => model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { Name: "Admit", ContainingType.Name: "ShellSeal" }
                        && invocation.ArgumentList.Arguments is [{ } argument]
                        && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(argument.Expression).Symbol, window))
                    .ToArray();
                if (shown.Name == "ShowDialog")
                {
                    if (admits.Length > 0)
                    {
                        offenders.Add($"{where} {window.Name}: a modal dialog is admitted — it is the prompt the seal waits on");
                    }

                    continue;
                }

                if (admits is not [{ } admitted] || admitted.SpanStart > node.SpanStart)
                {
                    offenders.Add($"{where} {window.Name}: a modeless window is shown without ShellSeal.Admit before it, "
                        + "so the seal does not hold in it");
                    continue;
                }

                SyntaxNode? earlier = method.DescendantNodes()
                    .Where(candidate => candidate.SpanStart < admitted.SpanStart)
                    .FirstOrDefault(candidate =>
                        (candidate is AssignmentExpressionSyntax { Left: MemberAccessExpressionSyntax target } assignment
                            && assignment.IsKind(SyntaxKind.AddAssignmentExpression)
                            && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(target.Expression).Symbol, window))
                        || (candidate is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddHandler" } added }
                            && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(added.Expression).Symbol, window)));
                if (earlier is not null)
                {
                    offenders.Add($"{where} {window.Name}: a subscription on the window (line {Line(earlier)}) runs ahead of "
                        + "ShellSeal.Admit, so it acts before the seal's check");
                }
            }
        }

        return offenders;
    }

    private static bool IsMainWindow(ITypeSymbol? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (type.Name == "MainWindow")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWindow(ITypeSymbol? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (type.ToDisplayString() == "System.Windows.Window")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The shell's compilation with <paramref name="file"/>'s
    /// tree replaced: its one <paramref name="anchor"/> becomes
    /// <paramref name="replacement"/>.</summary>
    private static CSharpCompilation PlantInto(string file, string anchor, string replacement)
    {
        CSharpCompilation compilation = ShellCompilation.Compilation;
        SyntaxTree tree = compilation.SyntaxTrees.Single(candidate => Path.GetFileName(candidate.FilePath) == file);
        return compilation.ReplaceSyntaxTree(
            tree,
            CSharpSyntaxTree.ParseText(PlantedText(file, anchor, replacement), (CSharpParseOptions)tree.Options, path: tree.FilePath));
    }

    /// <summary>Plants <c>anchor|=&gt;|replacement</c> into the hook's real file and reads it as
    /// the census does: by its syntax and where it binds.</summary>
    private static List<string> PlantedHookPart(string source)
    {
        string[] planted = source.Split("|=>|");
        CSharpCompilation compilation = PlantInto(InputManagerHookFile, planted[0], planted[1]);
        SyntaxTree tree = compilation.SyntaxTrees.Single(candidate => Path.GetFileName(candidate.FilePath) == InputManagerHookFile);
        return
        [
            .. InputManagerHookBindingOffenders(compilation),
            .. PastHandledOffenders([new Unit(InputManagerHookFile, (CompilationUnitSyntax)tree.GetRoot())]),
        ];
    }

    private static string PlantedText(string file, string anchor, string replacement)
    {
        string real = File.ReadAllText(Path.Combine(SourceText.ShellSourceRoot(), file));
        Assert.True(real.Split(anchor).Length == 2, $"the planted row no longer finds its one anchor in {file} — update the row");
        return real.Replace(anchor, replacement, StringComparison.Ordinal);
    }

    /// <summary>What acts on a double-click ahead of the seal's class handler:
    /// an override of <c>Control</c>'s double-click virtuals (it runs before
    /// the event is raised), or a click-count read the census has not
    /// reviewed.</summary>
    private static List<string> DoubleClickOffenders(IEnumerable<Unit> shell)
    {
        var offenders = new List<string>();
        foreach (Unit unit in shell)
        {
            foreach (MethodDeclarationSyntax method in unit.Root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(method => method.Modifiers.Any(SyntaxKind.OverrideKeyword)
                    && method.Identifier.ValueText is "OnMouseDoubleClick" or "OnPreviewMouseDoubleClick"))
            {
                offenders.Add($"{unit.Name}:{Line(method)} overrides {method.Identifier.ValueText} — Control calls it for a "
                    + "double-click rebuilt from a press the admission took, before the gate sees the event");
            }

            foreach (MemberAccessExpressionSyntax read in unit.Root.DescendantNodes()
                .OfType<MemberAccessExpressionSyntax>()
                .Where(access => access.Name.Identifier.ValueText == "ClickCount"))
            {
                string method = read.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText
                    ?? "a non-method member";
                if (!ClickCountAllowed.ContainsKey((unit.Name, method)))
                {
                    offenders.Add($"{unit.Name}:{Line(read)} reads a click count in {method} — review whether a press "
                        + "the admission took can reach it, then name it in ClickCountAllowed");
                }
            }
        }

        return offenders;
    }

    /// <summary>Class handlers the shell registers today, none of which carry
    /// input. #1515's <c>RealizedRowHold</c> hears a virtualizing panel ask
    /// before it recycles a container, which only its own layout pass
    /// raises. CB-19's <c>ComboBoxRowPlaces</c> hears a combo box and its
    /// rows change size, a layout event that carries no input.</summary>
    private static bool IsKnownNonInput(string routed) =>
        routed is "FrameworkElement.LoadedEvent" or "TextBoxBase.TextChangedEvent"
            or "VirtualizingStackPanel.CleanUpVirtualizedItemEvent" or "FrameworkElement.SizeChangedEvent";

    private static bool PastHandled(InvocationExpressionSyntax invocation)
    {
        SeparatedSyntaxList<ArgumentSyntax> arguments = invocation.ArgumentList.Arguments;
        return arguments.Count >= 3
            && arguments.Any(argument => argument.Expression is LiteralExpressionSyntax literal
                && literal.IsKind(SyntaxKind.TrueLiteralExpression)
                && (argument.NameColon is null
                    ? arguments.IndexOf(argument) == 2
                    : argument.NameColon.Name.Identifier.ValueText == "handledEventsToo"));
    }

    private static IEnumerable<Unit> ShellUnits() =>
        Directory.EnumerateFiles(SourceText.ShellSourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => new Unit(Path.GetFileName(path), CSharpSource.LoadPath(path).Root));

    /// <summary>The shell's compilation with <paramref name="source"/> added
    /// as <c>Planted.cs</c>, which must bind without an error, so a planted
    /// row is judged as the shell's own code would be.</summary>
    private static CSharpCompilation WithPlanted(string source, CSharpCompilation? into = null)
    {
        SyntaxTree planted = CSharpSyntaxTree.ParseText(
            "using System.Windows;\nusing System.Windows.Controls;\nusing System.Windows.Input;\nnamespace SlateWindows;\n" + source,
            (CSharpParseOptions)ShellCompilation.Compilation.SyntaxTrees.First().Options,
            path: "Planted.cs");
        CSharpCompilation compilation = (into ?? ShellCompilation.Compilation).AddSyntaxTrees(planted);
        Diagnostic[] errors = [.. ShellCompilation.ModelOf(compilation, planted).GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)];
        Assert.True(errors.Length == 0, "the planted source does not bind:\n  " + string.Join("\n  ", errors.Select(error => error.ToString())));
        return compilation;
    }

    /// <summary>A compilation with no shell code, for a row planted only in
    /// XAML.</summary>
    private static readonly CSharpCompilation NoShellCode = CSharpCompilation.Create("no-shell-code");

    /// <summary>The offenders a planted row added, so a row never passes on
    /// a finding in the shell's own sources.</summary>
    private static List<string> PlantedOnly(List<string> offenders) =>
        [.. offenders.Where(offender => offender.StartsWith("Planted.", StringComparison.Ordinal))];

    /// <summary>The offenders in the planted source alone, bound in the whole
    /// shell's compilation and read from the planted tree: the detector names
    /// an offender by the file it stands in, so reading the shell's own trees
    /// again adds nothing the row keeps.</summary>
    private static List<string> PlantedOnly(
        CSharpCompilation planted, Func<CSharpCompilation, IEnumerable<SyntaxTree>, List<string>> offenders) =>
        PlantedOnly(offenders(planted, TreesNamed(planted, "Planted")));

    /// <summary>The compilation's trees in the file <paramref name="file"/>,
    /// named with or without its extension; there must be one.</summary>
    private static SyntaxTree[] TreesNamed(CSharpCompilation compilation, string file)
    {
        SyntaxTree[] named = [.. SourceTrees(compilation).Where(tree =>
            Path.GetFileName(tree.FilePath) == file || Path.GetFileNameWithoutExtension(tree.FilePath) == file)];
        Assert.True(named.Length == 1, $"the census expected one {file} to read, and found {named.Length}");
        return named;
    }

    private static IEnumerable<(string Name, XElement Root)> ShellXaml() =>
        Directory.EnumerateFiles(SourceText.ShellSourceRoot(), "*.xaml", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => (Path.GetFileName(path), XDocument.Load(path, LoadOptions.SetLineInfo).Root!));

    private static IEnumerable<Unit> WindowUnits() =>
        Directory.EnumerateFiles(SourceText.ShellSourceRoot(), "MainWindow*.cs", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => new Unit(Path.GetFileName(path), CSharpSource.LoadPath(path).Root));

    private static CompilationUnitSyntax Parse(string source) =>
        (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview)).GetRoot();

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
