// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using uniffi.slate_uniffi;

namespace SlateWindows.Reading;

/// <summary>
/// One block-embed card's resolved content (W3-5), fetched on the
/// background task alongside the other reading artifacts. A null
/// <see cref="Resolution"/> is the PER-KEY degraded state — an FFI
/// failure or a note-wide budget refusal — rendered as a header-only
/// card that still activates through <c>ReadingMatchLink</c>.
/// <see cref="Alt"/> is the embed link record's authored display
/// text, threaded so image cards title from the author's alt (the
/// mac batch precedent, minus its fallback path's alt loss).
/// </summary>
/// <summary><see cref="ImageBudgetRefused"/> marks a SUCCESSFULLY
/// resolved image whose payload the note-wide byte pool refused: the
/// card keeps its true identity and destination, only the bytes are
/// absent, and the builder says exactly that (round 1 [medium]: a
/// budget refusal must never claim decode failure or turn an image
/// into a "note").</summary>
/// <summary><see cref="ImageDecode"/> is an SVG image's decode, done on the
/// same background task (#1634): the dispatcher only places it.</summary>
internal sealed record ReadingEmbedArtifact(
    string Key,
    string? Alt,
    EmbedPreviewResolution? Resolution,
    bool ImageBudgetRefused = false,
    BaseEmbedProjection? BaseProjection = null,
    ReadingEmbedImageDecode? ImageDecode = null);

/// <summary>
/// #1634: an SVG embed's decode, done off the dispatcher with its
/// resolution. An SVG decode can wait out its whole 5 s budget (#1581), and
/// a dispatcher blocked that long when the reading view takes focus leaves
/// NVDA on its IAccessible fallback. <see cref="Source"/> is frozen, so the
/// dispatcher can place it; when it is null, <see cref="FailureReason"/> is
/// core's sentence for a decode past its budget, refused at the cap,
/// refused because its bytes ran past their budget before (the same
/// sentence as the first time), stopped by the projection's decode
/// deadline (#1635), or refused by the guard for what it would cost to
/// decode (#1610); or null for an ordinary failure, whose sentence is the
/// builder's.
/// <see cref="BudgetRefused"/> marks a decode the projection's decoded-pixel
/// pool refused, before its raster was allocated or before it began, which
/// the builder states as the budget notice. <see cref="ReservedPixels"/> is
/// what the decode took from that pool: the build starts its own pool with
/// them spent and doesn't charge the image again, so SVGs and rasters share
/// one budget (Codex round 2).
/// </summary>
internal sealed record ReadingEmbedImageDecode(
    System.Windows.Media.ImageSource? Source,
    string? FailureReason,
    bool BudgetRefused = false,
    long ReservedPixels = 0);

/// <summary>
/// #1955 (CB-46 row 46-71): the SVG embeds the reading view decoded, kept
/// so a later projection of the same bytes places the image without
/// decoding it again. A decode is the same decode when its bytes are the
/// same: the key is the SHA-256 the decoder's timeout memory keys by
/// (<see cref="EditorInteractionCoordinator.SvgDecodeTimeoutMemory.KeyOf"/>).
/// The raster depends on nothing else: it is drawn on a transparent ground
/// at a size the decoder fixes from the document alone, so neither the
/// theme nor the display's DPI is part of it. An edit gives new bytes and so
/// a new key; a rename or a move keeps the bytes and so the image; an entry
/// no note shows any more goes as newer ones arrive, and the app's cache
/// empties when its vault closes. A decode still running then is not kept:
/// a refresh reads the cache's <see cref="Generation"/> as it starts, the
/// close advances it, and <see cref="Add"/> refuses the older one.
/// Only a decode that returned a frozen
/// image is kept, as a copy of its pixels alone, with the pixels it took
/// from its projection's pool, so a hit takes the same pixels and the
/// projection's identity is unchanged. It holds at most
/// <see cref="MaximumEntries"/> entries and <see cref="MaximumPixels"/>
/// pixels; past either it drops the least recently used. Refresh workers on
/// several tabs read and write it, so every member takes its lock.
/// </summary>
internal sealed class ReadingSvgDecodeCache
{
    /// <summary>The entries the app's cache holds: as many as one note
    /// resolves.</summary>
    internal const int MaximumEntries = ReadingContentViewModel.MaximumResolvedEmbedsPerNote;

    /// <summary>The pixels the app's cache holds, about 32 MB of 32-bit
    /// rasters: half of one projection's decoded-pixel pool.</summary>
    internal const long MaximumPixels = 8_000_000;

    private static readonly ReadingSvgDecodeCache s_process = new();

    [ThreadStatic]
    private static ReadingSvgDecodeCache? s_forTests;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, System.Windows.Media.ImageSource Source, long Pixels)>> _entries =
        new(StringComparer.Ordinal);

    /// <summary>Least recently used first.</summary>
    private readonly LinkedList<(string Key, System.Windows.Media.ImageSource Source, long Pixels)> _order = new();

    private readonly int _maximumEntries;
    private readonly long _maximumPixels;
    private long _pixels;
    private long _generation;

    internal ReadingSvgDecodeCache(int maximumEntries = MaximumEntries, long maximumPixels = MaximumPixels)
    {
        _maximumEntries = maximumEntries;
        _maximumPixels = maximumPixels;
    }

    /// <summary>Test seam: a caller thread's own cache, in place of the
    /// process's.</summary>
    internal static ReadingSvgDecodeCache? ForTests
    {
        get => s_forTests;
        set => s_forTests = value;
    }

    /// <summary>Test seam: the process's own cache is not used. The
    /// unit-test host sets it as it loads, so a fact that counts decodes is
    /// not answered by an earlier fact's; a fact's own cache is always used.
    /// Never set by the app.</summary>
    internal static bool ProcessCacheOffForTests { get; set; }

    /// <summary>The cache a projection on this thread uses, or null for
    /// none.</summary>
    internal static ReadingSvgDecodeCache? Current =>
        s_forTests ?? (ProcessCacheOffForTests ? null : s_process);

    /// <summary>Test seam: the process's own cache, whatever
    /// <see cref="ProcessCacheOffForTests"/> says.</summary>
    internal static ReadingSvgDecodeCache ProcessForTests => s_process;

    /// <summary>The vault closed: the app's cache lets every image go, and
    /// refuses each decode still running, so none outlives the vault it was
    /// read from.</summary>
    internal static void EmptyForVaultClose() => s_process.Clear();

    internal static string KeyOf(byte[] bytes) =>
        EditorInteractionCoordinator.SvgDecodeTimeoutMemory.KeyOf(bytes);

    internal int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    internal long Pixels
    {
        get
        {
            lock (_gate)
            {
                return _pixels;
            }
        }
    }

    /// <summary>How many times the cache has been cleared. A refresh reads
    /// it as it starts and hands it to <see cref="Add"/>, so a decode
    /// that ends after a <see cref="Clear"/> keeps nothing from before it
    /// (otherwise a decode still running when the vault closed would add
    /// the closed vault's image after the close emptied the cache).</summary>
    internal long Generation
    {
        get
        {
            lock (_gate)
            {
                return _generation;
            }
        }
    }

    /// <summary>The image kept for <paramref name="key"/> and the pixels its
    /// decode took, when they fit in <paramref name="room"/>, which makes it
    /// the most recently used. One that does not fit is left where it
    /// is.</summary>
    internal bool TryGet(string key, long room, out System.Windows.Media.ImageSource? source, out long pixels)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var node) || node.Value.Pixels > room)
            {
                source = null;
                pixels = 0;
                return false;
            }
            _order.Remove(node);
            _order.AddLast(node);
            source = node.Value.Source;
            pixels = node.Value.Pixels;
            return true;
        }
    }

    /// <summary>Keeps a decode's frozen image, as a copy of its pixels alone
    /// (<see cref="PixelsOnly"/>). An image that is not frozen, or larger
    /// than the whole pixel bound, or read at a <paramref name="generation"/>
    /// a <see cref="Clear"/> has passed, is not kept; a key already held is
    /// replaced.</summary>
    internal void Add(string key, System.Windows.Media.ImageSource source, long pixels, long generation)
    {
        if (!source.IsFrozen || pixels < 0 || pixels > _maximumPixels)
        {
            return;
        }
        source = PixelsOnly(source);
        lock (_gate)
        {
            if (generation != _generation)
            {
                return;
            }
            if (_entries.Remove(key, out var held))
            {
                _order.Remove(held);
                _pixels -= held.Value.Pixels;
            }
            _entries[key] = _order.AddLast((key, source, pixels));
            _pixels += pixels;
            while (_entries.Count > _maximumEntries || _pixels > _maximumPixels)
            {
                var oldest = _order.First!;
                _order.RemoveFirst();
                _entries.Remove(oldest.Value.Key);
                _pixels -= oldest.Value.Pixels;
            }
        }
    }

    /// <summary>Lets every image go and advances <see cref="Generation"/>,
    /// so a decode read before it is not kept.</summary>
    internal void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _order.Clear();
            _pixels = 0;
            _generation++;
        }
    }

    /// <summary>The decoder's image holds the PNG it was read from as its
    /// <c>StreamSource</c>, so the bound would not count all it holds. A copy
    /// of its frozen pixels holds the raster alone. An image the copy cannot
    /// be made from is kept as it is.</summary>
    private static System.Windows.Media.ImageSource PixelsOnly(System.Windows.Media.ImageSource source)
    {
        if (source is not System.Windows.Media.Imaging.BitmapImage { StreamSource: not null } image
            || image.PixelWidth <= 0
            || image.PixelHeight <= 0)
        {
            return source;
        }
        try
        {
            int stride = checked((image.PixelWidth * image.Format.BitsPerPixel + 7) / 8);
            byte[] pixels = new byte[checked(stride * image.PixelHeight)];
            image.CopyPixels(pixels, stride, 0);
            var copy = System.Windows.Media.Imaging.BitmapSource.Create(
                image.PixelWidth, image.PixelHeight, image.DpiX, image.DpiY, image.Format, image.Palette, pixels, stride);
            copy.Freeze();
            return copy;
        }
        catch (Exception exception) when (
            exception is not OutOfMemoryException
                and not StackOverflowException
                and not AccessViolationException)
        {
            return source;
        }
    }
}

/// <summary>
/// W4-6 (#738, contract C10): the layered `.base` embed card's data —
/// core's audio summary, counts, and warnings from ONE ephemeral
/// execute (handle closed before this record exists, INV-2). The
/// reading view renders these as in-range TEXT: an embedded live grid
/// is blank in say-all (G28), so the card speaks the summary and the
/// jump affordance opens the real tab surface. A failed execute
/// carries its message in <see cref="ExecuteError"/> — the card says
/// so instead of pretending the base is empty.
/// </summary>
internal sealed record BaseEmbedProjection(
    string TargetPath,
    string AudioSummary,
    ulong ShownCount,
    ulong TotalCount,
    string[] Warnings,
    string? ViewError,
    string? ExecuteError);
