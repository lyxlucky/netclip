using System.Collections.Concurrent;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using NetClip.Core.Logging;

namespace NetClip.App.Services;

/// <summary>
/// Thread-safe bounded LRU bitmap cache that decodes PNG thumbnails and previews off the UI thread
/// with in-flight deduplication so scrolling/refreshing never blocks the Avalonia UI thread.
/// </summary>
public sealed class AsyncBitmapCache
{
    public static AsyncBitmapCache Shared { get; } = new(maxEntries: 96);

    private readonly int _maxEntries;
    private readonly object _lruGate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, Bitmap Bitmap)>> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, Bitmap Bitmap)> _lru = new();
    private readonly ConcurrentDictionary<string, Task<Bitmap?>> _inflight = new(StringComparer.OrdinalIgnoreCase);

    public AsyncBitmapCache(int maxEntries = 96)
    {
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

    public Bitmap? TryGetCached(string? fullPath, int decodeWidth)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return null;
        }

        var key = BuildKey(fullPath, decodeWidth);
        lock (_lruGate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                return node.Value.Bitmap;
            }
        }

        return null;
    }

    public Task<Bitmap?> LoadAsync(string? fullPath, int decodeWidth)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return Task.FromResult<Bitmap?>(null);
        }

        var cached = TryGetCached(fullPath, decodeWidth);
        if (cached is not null)
        {
            return Task.FromResult<Bitmap?>(cached);
        }

        var key = BuildKey(fullPath, decodeWidth);
        return _inflight.GetOrAdd(key, _ => DecodeAndCacheAsync(key, fullPath, decodeWidth));
    }

    private async Task<Bitmap?> DecodeAndCacheAsync(string key, string fullPath, int decodeWidth)
    {
        try
        {
            var decoded = await Task.Run(() =>
            {
                if (!File.Exists(fullPath))
                {
                    return null;
                }

                try
                {
                    var sw = Stopwatch.GetTimestamp();
                    using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    var bmp = decodeWidth > 0 ? Bitmap.DecodeToWidth(fs, decodeWidth) : new Bitmap(fs);
                    var elapsedMs = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
                    if (elapsedMs > AppLogEvents.SlowBitmapDecodeThresholdMs)
                    {
                        AppLoggerHub.CreateLogger<AsyncBitmapCache>().BitmapDecodeSlow(
                            LogCorrelation.FileNameOnly(fullPath),
                            decodeWidth,
                            elapsedMs);
                    }

                    return bmp;
                }
                catch (Exception ex)
                {
                    AppLoggerHub.CreateLogger<AsyncBitmapCache>().BitmapDecodeFailed(
                        ex,
                        LogCorrelation.FileNameOnly(fullPath),
                        decodeWidth);
                    return null;
                }
            }).ConfigureAwait(false);

            if (decoded is not null)
            {
                Put(key, decoded);
            }

            return decoded;
        }
        finally
        {
            _inflight.TryRemove(key, out _);
        }
    }

    private void Put(string key, Bitmap bitmap)
    {
        lock (_lruGate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                _lru.AddFirst(new LinkedListNode<(string, Bitmap)>((key, bitmap)));
                _map[key] = _lru.First!;
                return;
            }

            var node = new LinkedListNode<(string, Bitmap)>((key, bitmap));
            _lru.AddFirst(node);
            _map[key] = node;

            while (_map.Count > _maxEntries && _lru.Last is not null)
            {
                var tail = _lru.Last;
                _lru.RemoveLast();
                _map.Remove(tail.Value.Key);
                // Do not forcibly Dispose() evicted Bitmap here because an Avalonia Image control
                // may still hold a render reference; letting GC finalize unreferenced bitmaps avoids render crashes.
            }
        }
    }

    public void InvalidatePath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return;
        lock (_lruGate)
        {
            var keysToRemove = _map.Keys.Where(k => k.StartsWith(fullPath + "|", StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var k in keysToRemove)
            {
                if (_map.Remove(k, out var node))
                {
                    _lru.Remove(node);
                }
            }
        }
    }

    private static string BuildKey(string fullPath, int decodeWidth) => $"{fullPath}|{decodeWidth}";
}
