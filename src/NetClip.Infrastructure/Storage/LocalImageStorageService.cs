using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.Infrastructure.Storage;

public sealed class LocalImageStorageService : IImageStorageService
{
    public string ImagesDirectory { get; }

    public LocalImageStorageService(string imagesDirectory)
    {
        ImagesDirectory = imagesDirectory;
        Directory.CreateDirectory(ImagesDirectory);
    }

    public async Task<string> SavePngAsync(string contentHash, byte[] pngBytes, CancellationToken ct = default)
    {
        Directory.CreateDirectory(ImagesDirectory);
        var fileName = $"{contentHash}.png";
        var fullPath = Path.Combine(ImagesDirectory, fileName);
        if (!File.Exists(fullPath))
        {
            var tempPath = fullPath + ".tmp";
            await File.WriteAllBytesAsync(tempPath, pngBytes, ct).ConfigureAwait(false);
            File.Move(tempPath, fullPath, overwrite: true);
        }

        return fileName;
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
        catch (IOException)
        {
            // Ignore transient file locks (e.g., thumbnail stream still finishing decode)
        }
    }

    public Task<OrphanImageCleanupResult> CleanupOrphanImagesAsync(
        IReadOnlySet<string> referencedImageNames,
        CancellationToken ct = default)
    {
        if (!Directory.Exists(ImagesDirectory))
        {
            return Task.FromResult(new OrphanImageCleanupResult(0, 0));
        }

        var deletedCount = 0;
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
                // Skip files currently locked by thumbnail decoding or external drag
            }
            catch (UnauthorizedAccessException)
            {
                // Skip files without delete permission
            }
        }

        return Task.FromResult(new OrphanImageCleanupResult(deletedCount, reclaimedBytes));
    }
}
