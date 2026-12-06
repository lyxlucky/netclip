using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.TestKit.Fakes;

public sealed record GatewayWriteRecord(
    ClipboardEntry Entry,
    byte[]? ImageBytes,
    IReadOnlyList<ClipboardFormatData>? RichFormats,
    bool AsPlainText);

/// <summary>
/// Programmable recording fake for IClipboardGateway supporting queued reads,
/// write history inspection, and failure injection.
/// </summary>
public sealed class FakeClipboardGateway : IClipboardGateway
{
    private readonly Queue<ClipboardPayload?> _readQueue = new();
    private readonly List<GatewayWriteRecord> _writes = [];

    public ClipboardPayload? NextPayload { get; set; }
    public bool WriteResult { get; set; } = true;
    public Exception? ReadException { get; set; }
    public Exception? WriteException { get; set; }

    public IReadOnlyList<GatewayWriteRecord> Writes => _writes;
    public GatewayWriteRecord? LastWrite => _writes.Count > 0 ? _writes[^1] : null;
    public ClipboardEntry? LastWrittenEntry => LastWrite?.Entry;
    public bool LastWrittenAsPlainText => LastWrite?.AsPlainText ?? false;

    public void EnqueueRead(ClipboardPayload? payload) => _readQueue.Enqueue(payload);

    public Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (ReadException is not null)
        {
            throw ReadException;
        }

        if (_readQueue.Count > 0)
        {
            return Task.FromResult(_readQueue.Dequeue());
        }

        return Task.FromResult(NextPayload);
    }

    public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        => WriteAsync(entry, imageBytes, richFormats: null, asPlainText: false, ct);

    public Task<bool> WriteAsync(
        ClipboardEntry entry,
        byte[]? imageBytes,
        IReadOnlyList<ClipboardFormatData>? richFormats,
        bool asPlainText,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (WriteException is not null)
        {
            throw WriteException;
        }

        _writes.Add(new GatewayWriteRecord(entry, imageBytes, richFormats, asPlainText));
        return Task.FromResult(WriteResult);
    }

    public void ResetWrites() => _writes.Clear();
}
