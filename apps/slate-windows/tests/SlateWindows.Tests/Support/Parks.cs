// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SlateWindows.Tests;

/// <summary>
/// The bound a park waits with (#2150). A park is a wait whose answer
/// nothing reads, on a thread other than its fact's: a seam the product
/// calls, a worker, a test double. When its bound runs out before the fact
/// releases it, the work it held goes on early and the fact's premise breaks
/// without a word, so its bound must outlast every fact that can reach it.
/// </summary>
/// <remarks>
/// <para>
/// Six minutes is past the longest budget plus unwind grace any fact gives
/// <see cref="StaThread"/> (310 s on 2026-12-14:
/// <c>RescanTests.ChangeFeed</c>'s 300 s budget with the default 10 s
/// grace), with 50 s of room. <c>TestWaitCensus</c>'s rule 5b holds every
/// budget plus grace below it, so the room cannot shrink unseen.
/// </para>
/// <para>
/// It stays under the hang dump of every step that runs the unit project:
/// the app job's and the pilot's app tests (10 min), the nightly stress run
/// (10 min) and the model shards (70 and 45 min), with 2 min to spare for
/// the blocked fact's other steps. The census reads those limits from the
/// workflows, so a shorter one fails it by name. A parked worker on a path
/// no release reaches is still bounded inside every job.
/// </para>
/// <para>
/// A park whose expiry is the fact's design keeps its short bound and takes
/// the recorded form instead: it records that it ran out, and its fact
/// asserts the record (rule 5's answer used). The gate project does not
/// compile this file; its parks take three minutes, under its 5 min hang
/// dump (<c>TestWaitCensus.GateParkBound</c>).
/// </para>
/// </remarks>
internal static class Parks
{
    /// <summary>Six minutes: past every fact's budget, under every job's
    /// hang dump.</summary>
    internal static readonly TimeSpan Bound = TimeSpan.FromMinutes(6);
}
