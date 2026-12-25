// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;

namespace SlateWindows.Tests;

/// <summary>
/// An Enter held for 46 key-downs under NVDA 2026.3.1, as Slate received it on 2026-12-24
/// (plan 47 CB-46, #2222): 500 ms to the first repeat, then 33 ms. Each step is a key-down (D)
/// or a key-up (U), its message time in milliseconds after the press, and where it arrived: the
/// place the press was made in (p) or the text it opened (t). The previous-key-state bit was
/// clear on every key-down.
/// </summary>
internal static class RecordedHolds
{
    /// <summary>Enter pressed on a row of the Files tree.</summary>
    internal const string FilesRow =
        "D0p U515t D515t U515t D562t U562t D609t U609t D656t U656t D718t U718t D781t U781t D828t U828t "
        + "D890t U890t D953t U953t D1015t U1015t D1078t U1078t D1140t U1140t D1187t U1187t D1234t U1234t "
        + "D1297t U1297t D1343t U1343t D1390t U1390t D1437t U1437t D1484t U1484t D1531t U1531t D1578t "
        + "U1578t D1625t U1625t D1672t U1672t D1718t U1718t D1765t U1765t D1812t U1812t D1859t U1859t "
        + "D1906t U1906t D1953t U1953t D2000t U2000t D2047t U2047t D2093t U2093t D2140t U2140t D2187t "
        + "U2187t D2234t U2234t D2281t U2281t D2328t U2328t D2375t U2375t D2422t U2422t D2468t U2468t "
        + "D2515t U2515t D2562t U2562t D2609t U2609t D2656t U2656t D2703t U2703t";

    /// <summary>Enter pressed on a result of Quick Open.</summary>
    internal const string QuickOpenRow =
        "D0p U516t D516t U516t D563t U563t D610t U610t D656t U656t D703t U703t D750t U750t D797t U797t "
        + "D844t U844t D891t U891t D938t U938t D985t U985t D1031t U1031t D1078t U1078t D1141t U1141t D1188t "
        + "U1188t D1250t U1250t D1313t U1313t D1360t U1360t D1406t U1406t D1453t U1453t D1500t U1500t "
        + "D1547t U1547t D1578t U1578t D1641t U1641t D1688t U1688t D1735t U1735t D1781t U1781t D1828t "
        + "U1828t D1875t U1875t D1922t U1922t D1953t U1969t D2016t U2016t D2047t U2047t D2094t U2094t "
        + "D2156t U2156t D2203t U2203t D2250t U2250t D2297t U2297t D2328t U2328t D2375t U2375t D2422t "
        + "U2422t D2469t U2469t D2516t U2516t D2563t U2563t D2610t U2610t";

    /// <summary>Enter pressed in Quick Open's field, where NVDA sends the press as a pair too.</summary>
    internal const string QuickOpenField =
        "D0p U0p D516t U516t D578t U578t D641t U641t D688t U688t D750t U750t D797t U797t D844t U844t "
        + "D891t U891t D938t U938t D984t U984t D1031t U1031t D1078t U1078t D1125t U1125t D1172t U1172t "
        + "D1219t U1219t D1250t U1250t D1297t U1297t D1359t U1359t D1391t U1391t D1438t U1438t D1484t "
        + "U1500t D1531t U1547t D1578t U1594t D1625t U1625t D1672t U1672t D1734t U1734t D1766t U1766t "
        + "D1813t U1813t D1859t U1859t D1906t U1906t D1953t U1953t D2000t U2000t D2047t U2047t D2094t "
        + "U2094t D2141t U2141t D2188t U2188t D2234t U2234t D2281t U2281t D2328t U2328t D2375t U2375t "
        + "D2422t U2422t D2469t U2469t D2516t U2516t D2563t U2563t D2609t U2609t";

    /// <summary>Enter pressed on a card's row in the canvas outline, into the card's text.</summary>
    internal const string CanvasCardRow =
        "D0p U516t D516t U516t D562t U562t D625t U625t D687t U687t D734t U734t D781t U781t D828t U828t "
        + "D875t U875t D922t U922t D969t U969t D1016t U1016t D1062t U1062t D1109t U1109t D1156t U1156t "
        + "D1203t U1203t D1250t U1250t D1297t U1297t D1344t U1344t D1391t U1391t D1437t U1437t D1484t "
        + "U1484t D1531t U1531t D1578t U1578t D1625t U1625t D1672t U1672t D1719t U1719t D1766t U1766t "
        + "D1812t U1812t D1844t U1859t D1906t U1906t D1953t U1953t D2000t U2000t D2031t U2031t D2078t "
        + "U2078t D2125t U2125t D2172t U2172t D2219t U2219t D2266t U2266t D2312t U2312t D2359t U2359t "
        + "D2406t U2406t D2453t U2453t D2500t U2500t D2547t U2547t D2609t U2609t";

    internal static IEnumerable<(bool Down, int At, bool InTheText)> Steps(string hold) =>
        hold.Split(' ').Select(step =>
            (step[0] == 'D', int.Parse(step.AsSpan(1, step.Length - 2), CultureInfo.InvariantCulture), step[^1] == 't'));
}
