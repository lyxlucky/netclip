using System.Collections.Concurrent;
using System.Globalization;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;
using NetClip.Core.Abstractions;
using NetClip.Core.Logging;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.Services.Latex;

public sealed record LatexRenderCacheEntry(
    bool Succeeded,
    Bitmap? Bitmap,
    byte[]? PngBytes,
    int PixelWidth,
    int PixelHeight,
    string? ErrorMessage,
    double ElapsedMs,
    LatexErrorKind? ErrorKind = null,
    int? ErrorLimit = null);

/// <summary>
/// Thread-safe bounded LRU cache (default 64 entries) with in-flight deduplication
/// for rendered LaTeX Avalonia Bitmaps and PNG payloads.
/// Keyed by formula hash, display mode, font size, DPI scale, foreground and background colors
/// so Light/Dark theme toggles hit independent cache slots without flicker.
/// </summary>
public sealed class AsyncLatexRenderCache
{
    public const int DefaultMaxEntries = 64;
    private static AsyncLatexRenderCache? _shared;

    public static AsyncLatexRenderCache Shared => _shared ??= new AsyncLatexRenderCache(new SkiaLatexRenderer());

    public static void ConfigureShared(AsyncLatexRenderCache cache)
        => _shared = cache ?? throw new ArgumentNullException(nameof(cache));

    private readonly ILatexRenderService _renderer;
    private readonly int _maxEntries;
    private readonly object _lruGate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, LatexRenderCacheEntry Entry)>> _map = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, LatexRenderCacheEntry Entry)> _lru = new();
    private readonly ConcurrentDictionary<string, Task<LatexRenderCacheEntry>> _inflight = new(StringComparer.Ordinal);

    public AsyncLatexRenderCache(ILatexRenderService renderer, int maxEntries = DefaultMaxEntries)
    {
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _maxEntries = Math.Max(8, maxEntries);
    }

    public int CachedCount
    {
        get
        {
            lock (_lruGate)
            {
                return _map.Count;
            }
        }
    }

    public LatexRenderCacheEntry? TryGetCached(string latexExpression, LatexRenderOptions options)
    {
        if (string.IsNullOrWhiteSpace(latexExpression))
        {
            return null;
        }

        var key = BuildCacheKey(latexExpression, options, out _);
        return TryGetCachedByKey(key);
    }

    public Task<LatexRenderCacheEntry> RenderAsync(
        string latexExpression,
        LatexRenderOptions options,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(latexExpression))
        {
            return Task.FromResult(new LatexRenderCacheEntry(
                false,
                null,
                null,
                0,
                0,
                UserErrorMessageMapper.Default.MapLatexError(LatexErrorKind.Empty),
                0,
                LatexErrorKind.Empty));
        }

        var key = BuildCacheKey(latexExpression, options, out var hashHex);
        var cached = TryGetCachedByKey(key);
        if (cached is not null)
        {
            AppLoggerHub.CreateLogger<AsyncLatexRenderCache>().LatexRenderCompleted(
                LogCorrelation.Hash8(hashHex),
                options.IsDisplayMode,
                cached.PixelWidth,
                cached.PixelHeight,
                cacheHit: true,
                elapsedMs: 0);
            return Task.FromResult(cached);
        }

        var task = _inflight.GetOrAdd(key, _ => RenderAndCacheAsync(key, latexExpression, options));
        return ct.CanBeCanceled ? task.WaitAsync(ct) : task;
    }

    public Task<LatexRenderResult> RenderPngOnlyAsync(
        string latexExpression,
        LatexRenderOptions options,
        CancellationToken ct = default)
        => _renderer.RenderToPngAsync(latexExpression, options, ct);

    public void Clear()
    {
        lock (_lruGate)
        {
            _map.Clear();
            _lru.Clear();
        }
    }

    private LatexRenderCacheEntry? TryGetCachedByKey(string key)
    {
        lock (_lruGate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                return node.Value.Entry;
            }
        }

        return null;
    }

    private async Task<LatexRenderCacheEntry> RenderAndCacheAsync(
        string key,
        string latexExpression,
        LatexRenderOptions options)
    {
        try
        {
            var result = await _renderer.RenderToPngAsync(latexExpression, options, CancellationToken.None).ConfigureAwait(false);
            if (!result.Succeeded || result.PngBytes is null || result.PngBytes.Length == 0)
            {
                var errorKind = result.ErrorKind ?? UserErrorMessageMapper.ClassifyLatexError(result.ErrorMessage);
                return new LatexRenderCacheEntry(
                    Succeeded: false,
                    Bitmap: null,
                    PngBytes: null,
                    PixelWidth: 0,
                    PixelHeight: 0,
                    ErrorMessage: UserErrorMessageMapper.Default.MapLatexError(errorKind, result.ErrorLimit),
                    ElapsedMs: result.ElapsedMs,
                    ErrorKind: errorKind,
                    ErrorLimit: result.ErrorLimit);
            }

            Bitmap? bitmap = null;
            try
            {
                // Decode Avalonia Bitmap off the UI thread when Avalonia platform is initialized;
                // in headless unit tests without Avalonia platform, PngBytes remains valid.
                using var ms = new MemoryStream(result.PngBytes, writable: false);
                bitmap = new Bitmap(ms);
            }
            catch
            {
                bitmap = null;
            }

            var entry = new LatexRenderCacheEntry(
                Succeeded: true,
                Bitmap: bitmap,
                PngBytes: result.PngBytes,
                PixelWidth: result.PixelWidth,
                PixelHeight: result.PixelHeight,
                ErrorMessage: null,
                ElapsedMs: result.ElapsedMs);

            Put(key, entry);
            return entry;
        }
        finally
        {
            _inflight.TryRemove(key, out _);
        }
    }

    private void Put(string key, LatexRenderCacheEntry entry)
    {
        lock (_lruGate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                var updated = new LinkedListNode<(string, LatexRenderCacheEntry)>((key, entry));
                _lru.AddFirst(updated);
                _map[key] = updated;
                return;
            }

            var node = new LinkedListNode<(string, LatexRenderCacheEntry)>((key, entry));
            _lru.AddFirst(node);
            _map[key] = node;

            while (_map.Count > _maxEntries && _lru.Last is not null)
            {
                var tail = _lru.Last;
                _lru.RemoveLast();
                _map.Remove(tail.Value.Key);
            }
        }
    }

    public static string BuildCacheKey(string latexExpression, LatexRenderOptions options, out string formulaHashHex)
    {
        formulaHashHex = ContentHashHelper.ComputeTextHash(latexExpression);
        var fg = (options.ForegroundColorHex ?? "#191C1D").Trim().ToUpperInvariant();
        var bg = string.IsNullOrWhiteSpace(options.BackgroundColorHex)
            ? "TRANSPARENT"
            : options.BackgroundColorHex.Trim().ToUpperInvariant();

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{formulaHashHex}|{(options.IsDisplayMode ? 'D' : 'I')}|{options.FontSize:F1}|{options.DpiScale:F2}|{fg}|{bg}|{options.MaxWidthPixels}");
    }
}
