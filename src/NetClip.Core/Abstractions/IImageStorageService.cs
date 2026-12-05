using NetClip.Core.Models;

namespace NetClip.Core.Abstractions;

public interface IImageStorageService
{
    string ImagesDirectory { get; }
    Task<string> SavePngAsync(string contentHash, byte[] pngBytes, CancellationToken ct = default);
    string GetFullPath(string relativeImagePath);
    Task<byte[]?> ReadPngAsync(string relativeImagePath, CancellationToken ct = default);
    void DeleteIfExists(string? relativeImagePath);
    Task<OrphanImageCleanupResult> CleanupOrphanImagesAsync(
        IReadOnlySet<string> referencedImageNames,
        CancellationToken ct = default);
}
