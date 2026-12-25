// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#2222): <see cref="HeldEnterRule"/> over whole holds, with no window and no
/// clock. A sequence is written as <see cref="RecordedHolds"/> writes one, with three more steps:
/// R is a key-down with the previous-key-state bit set, K is another key, and S is a modifier. A
/// place is any letter. What acts is written as the time of each Enter that acts and its place.
/// </summary>
public sealed class HeldEnterRuleTests
{
    /// <summary>Of each recorded hold only the press acts, where it was made.</summary>
    [Theory]
    [InlineData(RecordedHolds.FilesRow)]
    [InlineData(RecordedHolds.QuickOpenRow)]
    [InlineData(RecordedHolds.QuickOpenField)]
    [InlineData(RecordedHolds.CanvasCardRow)]
    public void OfARecordedHoldOnlyThePressActs(string hold) => Assert.Equal("0p", Acts(hold, 500, 33));

    /// <summary>A hold that began somewhere else.</summary>
    [Theory]
    [InlineData("the keyboard's own", "D0r R500t R533t R566t U580t", "0r")]
    [InlineData("its press went to a native box", "R0t R33t R66t U80t", "")]
    [InlineData("NVDA takes it over after two raw repeats", "D0r R500t R533t U566t D566t U566t D613t U613t D660t U660t", "0r")]
    [InlineData("from a field, the keys moving inside the press", "D0f U0t D516t U516t D563t U563t D610t U610t", "0f")]
    [InlineData("from a field into a grid, which NVDA leaves to the keyboard", "D0f U0f D516g U516g D563g U563g D600g R633g R666g", "0f")]
    [InlineData("one repeat 300 ms late", "D0r U516t D516t U516t D563t U563t D863t U863t D910t U910t", "0r")]
    [InlineData("NVDA takes it over 300 ms after the last raw repeat", "D0r R500t U800t D800t U800t D801t U801t D850t U850t", "0r")]
    [InlineData("NVDA takes it over in a text after two raw repeats on the way there", "D0r R500x R533x U566t D566t U566t D613t U613t", "0r")]
    [InlineData("NVDA takes it over in a text 300 ms after two raw repeats on the way there", "D0r R500x R533x U833t D833t U833t D880t U880t D927t U927t D974t U974t", "0r")]
    [InlineData("from a field, with raw repeats on the way, NVDA's next pair 318 ms late", "D0f U0f D516x R549x R582x U900t D900t U900t D947t U947t D994t U994t", "0f")]
    [InlineData("from a row, NVDA sending the repeats it queued", "D0r U1200t D1200t U1200t D1201t U1201t D1203t U1203t D1232t U1232t D1279t U1279t", "0r")]
    [InlineData("from a cell's editor into its grid", "D0e U0e D516g R549g R582g R615g", "0e")]
    [InlineData("from a field that was slow to open", "D0f U0f D516f U516f D563f U563f D610f U610f D657t U657t D704t U704t", "0f 516f 563f 610f")]
    public void AHoldFromElsewhereActsNowhereElse(string hold, string sequence, string acts) =>
        Assert.True(Acts(sequence, 500, 33) == acts, $"{hold}: {Acts(sequence, 500, 33)} acted, not {acts}");

    /// <summary>A hold from a field whose first repeat comes later than any keyboard's delay,
    /// NVDA having queued its repeats while the text opened (red team M2). The first is taken for
    /// a press. The rest crowd in behind it and type nothing, nor does what follows.</summary>
    [Fact]
    public void OfABurstOnlyTheFirstActs() => Assert.Equal(
        "0f 1200t",
        Acts(
            "D0f U0f D1200t U1200t D1201t U1201t D1203t U1203t D1204t U1204t D1216t U1216t D1218t U1218t "
            + "D1232t U1232t D1279t U1279t D1326t U1326t D1373t U1373t",
            500,
            33));

    /// <summary>A hold that crossed from a field into a grid leaves Windows holding Enter, since
    /// NVDA keeps the finger's key-up. The reader's next press acts all the same, with the bit
    /// set, or in a text as a key-up and a pair, and so does its own hold (red team H1 and
    /// H2).</summary>
    [Theory]
    [InlineData("after an arrow", "D0f U0f D516g U516g D563g U563g D600g R633g R666g K2000 R3000g U3080g", "0f 3000g")]
    [InlineData("soon after an arrow", "D0f U0f D516g U516g D563g U563g D600g R633g R666g K760 R900g U980g", "0f 900g")]
    [InlineData("after an arrow, from a cell's editor", "D0e U0e D516g R549g R582g R615g K2000 R3000g U3080g", "0e 3000g")]
    [InlineData("after an arrow, held", "D0f U0f D516g R549g R582g K2000 R3000g R3500g R3533g U3550g", "0f 3000g 3500g 3533g")]
    [InlineData("in a text", "D0f U0f D516g U516g D563g U563g D600g R633g R666g U3000t D3000t U3000t", "0f 3000t")]
    [InlineData("in a text, 900 ms after the hold", "D0f U0f D516g U516g D563g U563g D600g R633g R666g U1566t D1566t U1566t", "0f 1566t")]
    [InlineData("in a text, 300 ms after the hold", "D0f U0f D516g U516g D563g U563g D600g R633g R666g R699g R732g R765g U1065t D1065t U1065t", "0f 1065t")]
    [InlineData("in a text, 300 ms after the hold, held", "D0f U0f D516g U516g D563g U563g D600g R633g R666g R699g R732g R765g U1065t D1065t U1065t D1581t U1581t D1628t U1628t", "0f 1065t 1581t 1628t")]
    [InlineData("in a text, the hold let go before a marked repeat", "D0f U0f D516g U516g D563g U563g D600g U3000t D3000t U3000t", "0f 3000t")]
    [InlineData("in a text, held", "D0f U0f D516g U516g D563g U563g D600g R633g R666g U1566t D1566t U1566t D2082t U2082t D2129t U2129t", "0f 1566t 2082t 2129t")]
    [InlineData("in a text, after an arrow", "D0f U0f D516g R549g R582g K2000 U3000t D3000t U3000t", "0f 3000t")]
    public void ThePressAfterAHoldThatCrossedActs(string press, string sequence, string acts) =>
        Assert.True(Acts(sequence, 500, 33) == acts, $"{press}: {Acts(sequence, 500, 33)} acted, not {acts}");

    /// <summary>A hold from a field that ends after one repeat (Codex round 2). Nothing follows the
    /// repeat, as nothing follows a press, so where it falls says which it is: from 20 ms before
    /// the keyboard's delay to 40 ms after it, once NVDA sent the press as a pair. In a grid NVDA
    /// leaves the repeat to the keyboard: a key-down alone, its bit clear and its key-up
    /// kept.</summary>
    [Theory]
    [InlineData(500, 33, "D0f U0f D516t U516t", "0f")]
    [InlineData(500, 33, "D0f U0f D500t U500t", "0f")]
    [InlineData(500, 33, "D0f U0f D480t U480t", "0f")]
    [InlineData(500, 33, "D0f U0f D540t U540t", "0f")]
    [InlineData(250, 33, "D0f U0f D230t U230t", "0f")]
    [InlineData(250, 33, "D0f U0f D266t U266t", "0f")]
    [InlineData(250, 33, "D0f U0f D290t U290t", "0f")]
    [InlineData(750, 33, "D0f U0f D730t U730t", "0f")]
    [InlineData(750, 33, "D0f U0f D766t U766t", "0f")]
    [InlineData(750, 33, "D0f U0f D790t U790t", "0f")]
    [InlineData(1000, 33, "D0f U0f D980t U980t", "0f")]
    [InlineData(1000, 33, "D0f U0f D1016t U1016t", "0f")]
    [InlineData(1000, 33, "D0f U0f D1040t U1040t", "0f")]
    [InlineData(500, 33, "D0f U0f D516g", "0f")]
    [InlineData(500, 33, "D0f U0f D500g R3000g U3080g", "0f 3000g")]
    [InlineData(500, 33, "D0f U0t D516t U516t", "0f")]
    [InlineData(500, 33, "D0f U16f D516t U532t", "0f")]
    [InlineData(500, 33, "D0f U0f D516t U516t D1016t U1016t", "0f 1016t")]
    public void AHoldFromAFieldWithOneRepeatActsNowhereElse(int delay, int interval, string sequence, string acts) =>
        Assert.Equal(acts, Acts(sequence, delay, interval));

    /// <summary>A real press just before or after that place acts, and so does one inside it when
    /// the field's Enter had a finger's key-up, or a tap no program sends, or a modifier has gone
    /// down since. With slow keys it acts anywhere.</summary>
    [Theory]
    [InlineData(500, 33, "D0f U0f D300t U300t", "0f 300t")]
    [InlineData(500, 33, "D0f U0f D479t U479t", "0f 479t")]
    [InlineData(500, 33, "D0f U0f D541t U541t", "0f 541t")]
    [InlineData(500, 33, "D0f U0f D600t U600t", "0f 600t")]
    [InlineData(500, 33, "D0f U0f D1200t U1200t", "0f 1200t")]
    [InlineData(250, 33, "D0f U0f D229t U229t", "0f 229t")]
    [InlineData(250, 33, "D0f U0f D291t U291t", "0f 291t")]
    [InlineData(1000, 33, "D0f U0f D979t U979t", "0f 979t")]
    [InlineData(1000, 33, "D0f U0f D1041t U1041t", "0f 1041t")]
    [InlineData(500, 33, "D0f U80f D516t U600t", "0f 516t")]
    [InlineData(500, 33, "D0f U80t D516t U600t", "0f 516t")]
    [InlineData(500, 33, "D0f U40f D516t U600t", "0f 516t")]
    [InlineData(1000, 1000, "D0f U0f D1000t U1000t", "0f 1000t")]
    [InlineData(500, 33, "D0f U0f S300 D516t U516t", "0f 516t")]
    [InlineData(500, 33, "D0f U0f D620g U3000t D3000t U3000t", "0f 620g 3000t")]
    public void ARealPressOutsideThatPlaceActs(int delay, int interval, string sequence, string acts) =>
        Assert.Equal(acts, Acts(sequence, delay, interval));

    /// <summary>A real press with a modifier, or after one was tapped (Ctrl stops speech), one repeat
    /// interval after a hold whose key-up NVDA kept (red team M1). By time alone it is the hold's
    /// next repeat. The modifier says it may not be, so it acts once nothing follows it.</summary>
    [Theory]
    [InlineData(500, 33, "D0r U516t D516t U516t D563t U563t S600 D650t U730t", "0r 650t")]
    [InlineData(500, 200, "D0r U516t D516t U516t D716t U716t D916t U916t S1000 D1116t U1216t", "0r 1116t")]
    [InlineData(500, 200, "D0f U0f D500g R700g R900g S1000 R1100g U1200g", "0f 1100g")]
    [InlineData(1000, 1000, "D0r U1016t D1016t U1016t D2016t U2016t D3016t U3016t S3500 D3916t U3916t", "0r 3916t")]
    [InlineData(1000, 400, "D0r U1016t D1016t U1016t D1416t U1416t D1816t U1816t S2000 D2216t U2216t", "0r 2216t")]
    public void APressWithinAHoldsRepeatActsAfterAModifier(int delay, int interval, string sequence, string acts) =>
        Assert.Equal(acts, Acts(sequence, delay, interval));

    /// <summary>What that costs: a hold that goes on through a modifier, and ends exactly one repeat
    /// after it, acts once. With one repeat more it does not.</summary>
    [Fact]
    public void AHoldThatEndsOneRepeatAfterAModifierActsOnce()
    {
        Assert.Equal("0r 566t", Acts("D0r R500t R533t S540 R566t U590t", 500, 33));
        Assert.Equal("0r", Acts("D0r R500t R533t S540 R566t R599t U620t", 500, 33));
    }

    /// <summary>A modifier going down while Enter is held ends nothing: the hold still acts nowhere
    /// else (Codex round 1). In a text NVDA leaves Enter with a modifier to the keyboard, so its
    /// pairs give way to the keyboard's own repeats while one is down.</summary>
    [Theory]
    [InlineData("the keyboard's own", "D0r R500t R533t S540 R566t R599t U620t", "0r")]
    [InlineData("a modifier before the first repeat", "D0r S200 R500t R533t R566t", "0r")]
    [InlineData("a modifier held, repeating before the first repeat", "D0r S20 S270 S303 S336 R500t R533t", "0r")]
    [InlineData("NVDA's pairs going on", "D0r U516t D516t U516t S540 D563t U563t D610t U610t", "0r")]
    [InlineData("NVDA's pairs giving way to the keyboard", "D0r U516t D516t U516t D563t U563t S570 D610t R643t R676t", "0r")]
    [InlineData("NVDA's pairs again once the modifier is let go", "D0r U516t D516t U516t S540 D563t R596t U629t D629t U629t D676t U676t", "0r")]
    [InlineData("from a field, a modifier before the first repeat", "D0f U0f S200 D516t R549t R582t", "0f")]
    [InlineData("from a field, a modifier after the one in doubt", "D0f U0f D516t U516t S530 D563t U563t D610t U610t", "0f")]
    [InlineData("the next repeat 300 ms late", "D0r R500t S520 R833t R866t", "0r")]
    [InlineData("NVDA taking it over late on a slow open", "D0r R500x R533x S600 U833t D833t U833t D880t U880t", "0r")]
    public void AModifierLetsNoHoldIn(string hold, string sequence, string acts) =>
        Assert.True(Acts(sequence, 500, 33) == acts, $"{hold}: {Acts(sequence, 500, 33)} acted, not {acts}");

    /// <summary>After a hold that crossed, Ctrl+Enter or Shift+Enter comes with the bit set, since
    /// Windows still holds Enter. It acts. So does a plain Enter after a modifier was
    /// tapped.</summary>
    [Theory]
    [InlineData("in the grid", "D0f U0f D516g U516g D563g U563g D600g R633g R666g S2000 R3000g U3080g", "0f 3000g")]
    [InlineData("in a text", "D0f U0f D516g U516g D563g U563g D600g R633g R666g S2000 R3000t U3080t", "0f 3000t")]
    [InlineData("in the grid, 300 ms after the hold", "D0f U0f D516g U516g D563g U563g D600g R633g R666g S800 R966g U1040g", "0f 966g")]
    [InlineData("in a text, a plain Enter", "D0f U0f D516g U516g D563g U563g D600g R633g R666g S2000 U3000t D3000t U3000t", "0f 3000t")]
    [InlineData("in a text, after a hold from a row", "D0r U516t D516t U516t D563t U563t S1200 D1500t U1580t", "0r 1500t")]
    public void APressWithAModifierAfterAHoldActs(string press, string sequence, string acts) =>
        Assert.True(Acts(sequence, 500, 33) == acts, $"{press}: {Acts(sequence, 500, 33)} acted, not {acts}");

    /// <summary>The reader's own hold goes on through a modifier.</summary>
    [Theory]
    [InlineData("the keyboard's own", "D0t R500t S520 R533t R566t U580t", "0t 500t 533t 566t")]
    [InlineData("a modifier before the first repeat", "D0t S200 R500t R533t", "0t 500t 533t")]
    [InlineData("under NVDA", "D0t U0t D516t U516t S530 D563t R596t U629t D629t U629t D676t U676t", "0t 516t 563t 596t 629t 676t")]
    [InlineData("the next repeat 300 ms late", "D0t R500t S520 R833t R866t", "0t 500t 833t 866t")]
    public void TheReadersOwnHoldGoesOnThroughAModifier(string hold, string sequence, string acts) =>
        Assert.True(Acts(sequence, 500, 33) == acts, $"{hold}: {Acts(sequence, 500, 33)} acted, not {acts}");

    /// <summary>A press made here acts, whatever came before it, and so does its own
    /// hold.</summary>
    [Theory]
    [InlineData("held, the keyboard's own", "D0t R500t R533t U550t", "0t 500t 533t")]
    [InlineData("held, under NVDA", "D0t U0t D516t U516t D563t U563t D610t U610t", "0t 516t 563t 610t")]
    [InlineData("held, NVDA taking it over", "D0t U500t D500t U500t D547t U547t", "0t 500t 547t")]
    [InlineData("held, under NVDA, two of its pairs crowding in", "D0t U0t D516t U516t D563t U563t D579t U579t D626t U626t", "0t 516t 563t 579t 626t")]
    [InlineData("whose key-up a native box took, then pressed again at once", "D0t D15t U95t", "0t 15t")]
    [InlineData("two presses 120 ms apart, just after a field opened the text", "D0f U0f D400t U400t D520t U520t", "0f 400t 520t")]
    [InlineData("one press 200 ms after a field opened the text", "D0f U0f D200t U200t", "0f 200t")]
    [InlineData("a tap, 400 ms after a row opened the text", "D0r U80t D400t U470t", "0r 400t")]
    [InlineData("after a hold was let go", "D0r R500t R533t U550t D610t U690t", "0r 610t")]
    [InlineData("two, 180 ms after a hold under NVDA was let go", "D0r U516t D516t U516t D563t U563t D743t U743t D863t U863t", "0r 743t 863t")]
    [InlineData("called a repeat, since NVDA kept the key-up of the last hold", "D0f U0f D516g U516g D563g U563g D600g R633g R3000g U3080g", "0f 3000g")]
    [InlineData("then another key", "D0f U0f D400t U400t K430", "0f 400t")]
    public void APressMadeHereActs(string press, string sequence, string acts) =>
        Assert.True(Acts(sequence, 500, 33) == acts, $"{press}: {Acts(sequence, 500, 33)} acted, not {acts}");

    /// <summary>The reader's own keyboard. Up to a repeat every 200 ms the pace tells a hold from
    /// presses. Above it the two look alike, and a reader who chose slow keys loses no press just
    /// after a field opened something (red team M3), so a hold from a field acts there as it did
    /// before. One from a row still does not: NVDA's key-up marks it, or the bit does.</summary>
    [Theory]
    [InlineData(500, 200, "D0f U0f D510t U510t D710t U710t D910t U910t", "0f")]
    [InlineData(500, 201, "D0f U0f D510t U510t D711t U711t D912t U912t", "0f 510t 711t 912t")]
    [InlineData(1000, 1000, "D0f U0f D900t U900t D1900t U1900t", "0f 900t 1900t")]
    [InlineData(500, 400, "D0f U0f D600t U600t D1000t U1000t", "0f 600t 1000t")]
    [InlineData(1000, 1000, "D0f U0f D1000f U1000f D2000t U2000t D3000t U3000t", "0f 1000f 2000t 3000t")]
    [InlineData(500, 500, "D0f U0f D400t U400t D520t U520t", "0f 400t 520t")]
    [InlineData(1000, 400, "D0r U1010t D1010t U1010t D1420t U1420t D1830t U1830t", "0r")]
    [InlineData(1000, 1000, "D0r R1000t R2000t U2100t", "0r")]
    [InlineData(1000, 1000, "D0r R1000t S1500 R2000t R3000t U3100t", "0r")]
    [InlineData(1000, 1000, "D0r S500 R1000t R2000t U2100t", "0r")]
    [InlineData(1000, 400, "D0r U1010t D1010t U1010t S1200 D1420t U1420t D1830t U1830t", "0r")]
    [InlineData(1000, 400, "D0r U1010t D1010t U1010t D1420t U1420t S3000 D3500t U3580t", "0r 3500t")]
    [InlineData(500, 1000, "D0r R500t S1000 R1500t R2500t", "0r")]
    [InlineData(500, 250, "D0c U250a D255a U260c D260c U260c", "0c")]
    [InlineData(1000, 400, "D0r R1000x R1400x U1800t D1800t U1800t D2200t U2200t D2600t U2600t", "0r")]
    [InlineData(500, 400, "D0r U500t D500t U500t D900t U900t D1700t U1700t D2100t U2100t", "0r 1700t 2100t")]
    public void TheRuleReadsTheKeyboardsOwnPace(int delay, int interval, string sequence, string acts) =>
        Assert.Equal(acts, Acts(sequence, delay, interval));

    /// <summary>The margin on each side of the interval, for the common setting and the
    /// slowest.</summary>
    [Theory]
    [InlineData(33, 0, true)]
    [InlineData(33, 63, true)]
    [InlineData(33, 101, true)]
    [InlineData(33, 102, false)]
    [InlineData(400, 239, false)]
    [InlineData(400, 240, true)]
    [InlineData(400, 560, true)]
    [InlineData(400, 561, false)]
    public void ARepeatsGapIsTheIntervalWithinItsMargin(int interval, int gap, bool repeats) =>
        Assert.Equal(repeats, new KeyRepeat(500, interval).IsARepeatsGap(gap));

    /// <summary>The Enters that act: a press or a repeat of one made there at once, and one in
    /// doubt once no other Enter goes on with it.</summary>
    private static string Acts(string sequence, int delay, int interval)
    {
        var repeat = new KeyRepeat(delay, interval);
        var rule = new HeldEnterRule();
        // The rule tells places apart by reference.
        var places = new Dictionary<char, object>();
        var acted = new List<string>();
        string? heldBack = null;
        void TheHeldBackActs()
        {
            if (heldBack is not null)
            {
                acted.Add(heldBack);
                heldBack = null;
                rule.TheDoubtWasAPress();
            }
        }

        foreach (string step in sequence.Split(' '))
        {
            if (step[0] == 'K')
            {
                TheHeldBackActs();
                rule.AnotherKey();
                continue;
            }

            if (step[0] == 'S')
            {
                rule.Modifier();
                continue;
            }

            int time = int.Parse(step.AsSpan(1, step.Length - 2), CultureInfo.InvariantCulture);
            if (!places.TryGetValue(step[^1], out object? place))
            {
                places[step[^1]] = place = new object();
            }

            if (step[0] == 'U')
            {
                rule.Up(time, place);
                continue;
            }

            bool raw = step[0] == 'R';
            if (!rule.GoesOnWithTheDoubt(time, raw, repeat))
            {
                TheHeldBackActs();
            }

            heldBack = null;
            switch (rule.Down(time, place, raw, repeat))
            {
                case EnterPress.New or EnterPress.Repeat:
                    acted.Add(step[1..]);
                    break;
                case EnterPress.InDoubt:
                    heldBack = step[1..];
                    break;
                default:
                    break;
            }
        }

        TheHeldBackActs();
        return string.Join(' ', acted);
    }
}
