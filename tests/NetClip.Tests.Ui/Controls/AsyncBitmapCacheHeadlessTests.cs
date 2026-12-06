using Avalonia.Headless.XUnit;
using AwesomeAssertions;
using NetClip.App.Services;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Controls;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class AsyncBitmapCacheHeadlessTests
{
    [AvaloniaFact]
    public async Task BoundedLruEvictsOldest_DeduplicatesInFlightLoads_AndHandlesCorruptFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_BmpCache_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var cache = new AsyncBitmapCache(maxEntries: 8);

            // Empty / missing paths return null safely
            (await cache.LoadAsync(null, 64)).Should().BeNull();
            (await cache.LoadAsync(Path.Combine(tempDir, "missing.png"), 64)).Should().BeNull();

            // Corrupted PNG returns null without crashing
            var corruptPath = Path.Combine(tempDir, "corrupt.png");
            await File.WriteAllBytesAsync(corruptPath, TestPngFactory.CreateCorruptedBytes());
            (await cache.LoadAsync(corruptPath, 64)).Should().BeNull();

            // Concurrent loads of the same image share a single decode task and return identical Bitmap reference
            var png0 = TestPngFactory.WritePngToFile(tempDir, "img_0.png", 64, 64);
            var tasks = Enumerable.Range(0, 6).Select(_ => cache.LoadAsync(png0, 32)).ToArray();
            var loaded = await Task.WhenAll(tasks);

            loaded.Should().OnlyContain(b => b != null);
            loaded.Distinct().Should().ContainSingle();
            cache.TryGetCached(png0, 32).Should().BeSameAs(loaded[0]);

            // Load 10 distinct PNGs into a maxEntries=8 cache -> strictly bounded <= 8
            string lastPng = png0;
            for (var i = 1; i <= 10; i++)
            {
                lastPng = TestPngFactory.WritePngToFile(tempDir, $"img_{i}.png", 32, 32);
                var bmp = await cache.LoadAsync(lastPng, 32);
                bmp.Should().NotBeNull();
            }

            cache.CachedCount.Should().BeLessThanOrEqualTo(8);
            // Earliest entry (img_0) should have been evicted by LRU
            cache.TryGetCached(png0, 32).Should().BeNull();
            cache.TryGetCached(lastPng, 32).Should().NotBeNull();

            // InvalidatePath removes specific cached bitmap
            cache.InvalidatePath(lastPng);
            cache.TryGetCached(lastPng, 32).Should().BeNull();
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
