// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SlateWindows.Canvas;

/// <summary>§G2 TG2-6 (G2-11, IG2-6, IG2-55, IG2-56): the note-creation
/// SEAM Convert Card to Note… writes through — the sidebar's own create
/// path (its session-work lease, the typed create outcomes, its history
/// barrier and tree refresh), reached from the canvas without the canvas
/// learning the sidebar. <see cref="TryCreateNote"/> is worker-safe and
/// runs INSIDE the canvas gate; <see cref="NoteLanded"/> touches UI-owned
/// state and is called on the dispatcher after the note landed.</summary>
internal interface ICanvasNoteCreator
{
    CanvasNoteCreateResult TryCreateNote(string path, string content);

    /// <summary>The convert's gesture (Plan 47 CB-39): called on the
    /// dispatcher past the verb's own checks, before the funnel runs.
    /// Answers the intent number the landing carries; the gate's work never
    /// takes one.</summary>
    long TakeCreateIntent();

    /// <summary>The note landed (committed, or published but unindexed):
    /// the structural history barrier, the tree refresh, and the
    /// unindexed caveat spoken AFTER the confirmation, never instead. The
    /// landing installs <paramref name="intentAtGesture"/> only while it is
    /// still the newest intent (Plan 47 CB-39).</summary>
    void NoteLanded(string path, string? caveat, long intentAtGesture);

    /// <summary>Plan 47 CB-46 (#2190): the busy sentence while a structural
    /// change runs, else null; read on the dispatcher at the convert's
    /// submit, before its intent. A creator with no change gate has none.</summary>
    string? StructuralChangeBusyReason => null;
}

/// <summary>The seam's answer — every arm the create path can take,
/// including the session-work refusal at shutdown (IG2-56).</summary>
internal abstract record CanvasNoteCreateResult
{
    private CanvasNoteCreateResult()
    {
    }

    /// <summary>The note is REAL on disk: committed (no caveat) or
    /// published-but-unindexed (the #1123 caveat to speak after).</summary>
    internal sealed record Landed(string? Caveat) : CanvasNoteCreateResult;

    /// <summary>A file already exists at the path — nothing written.</summary>
    internal sealed record Exists : CanvasNoteCreateResult;

    /// <summary>The vault refused the write for another reason.</summary>
    internal sealed record Failed(string Message) : CanvasNoteCreateResult;

    /// <summary>The sidebar's session work is shutting down — nothing ran.</summary>
    internal sealed record Unavailable : CanvasNoteCreateResult;
}
