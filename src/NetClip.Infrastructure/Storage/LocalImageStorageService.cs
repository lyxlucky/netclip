using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Logging;

namespace NetClip.Infrastructure.Storage;

public sealed class LocalImageStorageService : IImageStorageService
{
    private readonly ILogger<LocalImageStorageService> _logger;

    public string ImagesDirectory { get; }

    public LocalImageStorageService(string imagesDirectory, ILogger<LocalImageStorageService>? logger = null)
    {
        ImagesDirectory = imagesDirectory;
        _logger = logger ?? NullLogger<LocalImageStorageService>.Instance;
        Directory.CreateDirectory(ImagesDirectory);
    }

    public async Task<string> SavePngAsync(string contentHash, byte[] pngBytes, CancellationToken ct = default)
    {
        if (!IsSafeContentHash(contentHash))
        {
            _logger.ImageStoragePathRejected("invalid_content_hash");
            throw new ArgumentException("Invalid image content hash.", nameof(contentHash));
        }

        if (pngBytes is null || pngBytes.Length == 0)
        {
            throw new ArgumentException("Image payload cannot be empty.", nameof(pngBytes));
        }

        Directory.CreateDirectory(ImagesDirectory);
        var fileName = $"{contentHash}.png";
        var fullPath = ResolveSafePath(fileName);
        if (!File.Exists(fullPath))
        {
            var sw = Stopwatch.GetTimestamp();
            var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllBytesAsync(tempPath, pngBytes, ct).ConfigureAwait(false);
                File.Move(tempPath, fullPath, overwrite: true);
                _logger.ImageSaved(fileName, pngBytes.Length, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            }
            catch (Exception ex)
            {
                _logger.ImageSaveFailed(ex, fileName, pngBytes.Length);
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }

        return fileName;
    }

    private string ResolveSafePath(string fileName)
    {
        var fullDir = Path.GetFullPath(ImagesDirectory);
        if (!fullDir.EndsWith(Path.DirectorySeparatorChar))
        {
            fullDir += Path.DirectorySeparatorChar;
        }

        var fullPath = Path.GetFullPath(Path.Combine(fullDir, fileName));
        if (!fullPath.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase))
        {
            _logger.ImageStoragePathRejected("path_traversal_escape");
            throw new UnauthorizedAccessException("Image path escapes images directory.");
        }

        return fullPath;
    }

    private static bool IsSafeContentHash(string contentHash)
    {
        if (string.IsNullOrWhiteSpace(contentHash) || contentHash.Length < 8 || contentHash.Length > 128)
        {
            return false;
        }

        foreach (var ch in contentHash)
        {
            var isHexOrSafe = (ch >= '0' && ch <= '9') ||
                              (ch >= 'a' && ch <= 'f') ||
                              (ch >= 'A' && ch <= 'F') ||
                              ch == '-' || ch == '_';
            if (!isHexOrSafe)
            {
                return false;
            }
        }

        return true;
    }

    public string GetFullPath(string relativeImagePath)
    {
        return Path.Combine(ImagesDirectory, Path.GetFileName(relativeImagePath));
    }

    public async Task<byte[]?> ReadPngAsync(string relativeImagePath, CancellationToken ct = default)
    {
        var fullPath = GetFullPath(relativeImagePath);
        if (!File.Exists(fullPath))
        {
            return null;
        }

        return await File.ReadAllBytesAsync(fullPath, ct).ConfigureAwait(false);
    }

    public void DeleteIfExists(string? relativeImagePath)
    {
        if (string.IsNullOrWhiteSpace(relativeImagePath))
        {
            return;
        }

        var fullPath = GetFullPath(relativeImagePath);
        try
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch (IOException ex)
        {
            _logger.ImageDeleteSkippedLocked(Path.GetFileName(relativeImagePath), ex.Message);
        }
    }

    public Task<OrphanImageCleanupResult> CleanupOrphanImagesAsync(
        IReadOnlySet<string> referencedImageNames,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            if (!Directory.Exists(ImagesDirectory))
            {
                return new OrphanImageCleanupResult(0, 0);
            }

            var sw = Stopwatch.GetTimestamp();
            var deletedCount = 0;
            var skippedLocked = 0;
            long reclaimedBytes = 0;

            foreach (var filePath in Directory.EnumerateFiles(ImagesDirectory, "*.png", SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                var fileName = Path.GetFileName(filePath);
                if (referencedImageNames.Contains(fileName))
                {
                    continue;
                }

                try
                {
                    var length = new FileInfo(filePath).Length;
                    File.Delete(filePath);
                    deletedCount++;
                    reclaimedBytes += length;
                }
                catch (IOException)
                {
                    skippedLocked++;
                }
                catch (UnauthorizedAccessException)
                {
                    skippedLocked++;
                }
            }

            // Also clean stale *.tmp files older than 10 minutes left behind by abrupt crashes
            var staleCutoffUtc = DateTime.UtcNow.AddMinutes(-10);
            foreach (var tmpPath in Directory.EnumerateFiles(ImagesDirectory, "*.tmp", SearchOption.TopDirectoryOnly))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(tmpPath);
                    if (info.LastWriteTimeUtc < staleCutoffUtc)
                    {
                        var length = info.Length;
                        info.Delete();
                        deletedCount++;
                        reclaimedBytes += length;
                    }
                }
                catch (IOException)
                {
                    skippedLocked++;
                }
                catch (UnauthorizedAccessException)
                {
                    skippedLocked++;
                }
            }

            if (deletedCount > 0 || skippedLocked > 0)
            {
                _logger.OrphanImageCleanupCompleted(deletedCount, reclaimedBytes, skippedLocked, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            }

            return new OrphanImageCleanupResult(deletedCount, reclaimedBytes);
        }, ct);
    }
}
