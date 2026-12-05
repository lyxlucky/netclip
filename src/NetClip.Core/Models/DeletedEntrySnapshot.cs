namespace NetClip.Core.Models;

/// <summary>
/// Lightweight snapshot of a deleted clipboard entry and its associated rich formats,
/// allowing complete restoration (including group, hotkey, pin/protection flags, and image)
/// within the Undo grace window.
/// </summary>
public sealed record DeletedEntrySnapshot(
    ClipboardEntry Entry,
    IReadOnlyList<ClipboardFormatData> Formats);

/// <summary>
/// Summary of an orphan PNG image garbage-collection pass on disk.
/// </summary>
public sealed record OrphanImageCleanupResult(
    int DeletedFileCount,
    long ReclaimedBytes);
