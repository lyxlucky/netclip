using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.App.Services;

public sealed class AvaloniaClipboardGateway : IClipboardGateway
{
    private readonly ILogger<AvaloniaClipboardGateway> _logger;
    private readonly IRichClipboardFormatService _richFormatService;
    private Func<TopLevel?> _topLevelProvider;

    public AvaloniaClipboardGateway(
        IRichClipboardFormatService? richFormatService = null,
        ILogger<AvaloniaClipboardGateway>? logger = null)
    {
        _richFormatService = richFormatService ?? NullRichClipboardFormatService.Instance;
        _logger = logger ?? NullLogger<AvaloniaClipboardGateway>.Instance;
        _topLevelProvider = () => null;
    }

    public void AttachTopLevelProvider(Func<TopLevel?> provider)
    {
        _topLevelProvider = provider;
    }

    public async Task<ClipboardPayload?> ReadAsync(CancellationToken ct = default)
    {
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var topLevel = _topLevelProvider();
            var clipboard = topLevel?.Clipboard;
            if (clipboard is null)
            {
                return null;
            }

            return await ReadFromClipboardCoreAsync(
                () => clipboard.TryGetFilesAsync(),
                () => clipboard.TryGetBitmapAsync(),
                () => clipboard.TryGetTextAsync(),
                ct);
        });
    }

    internal async Task<ClipboardPayload?> ReadFromClipboardCoreAsync(
        Func<Task<IStorageItem[]?>> tryGetFilesAsync,
        Func<Task<Bitmap?>> tryGetBitmapAsync,
        Func<Task<string?>> tryGetTextAsync,
        CancellationToken ct = default,
        Func<int, CancellationToken, Task>? delayAsync = null)
    {
        var wait = delayAsync ?? Task.Delay;

        // Retry briefly in case another process still holds the OS clipboard lock
        for (var attempt = 0; attempt < 4; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var files = await tryGetFilesAsync();
                if (files is { Length: > 0 })
                {
                    var paths = files
                        .Select(f => f.TryGetLocalPath() ?? f.Path.OriginalString)
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();

                    if (paths.Length > 0)
                    {
                        return new ClipboardPayload
                        {
                            ContentType = ClipboardContentType.Files,
                            FilePaths = paths,
                            AllowLanBroadcast = false
                        };
                    }
                }

                using var bitmap = await tryGetBitmapAsync();
                if (bitmap is not null)
                {
                    using var ms = new MemoryStream();
                    bitmap.Save(ms, PngBitmapEncoderOptions.Default);
                    var bytes = ms.ToArray();
                    if (bytes.Length > 0)
                    {
                        return new ClipboardPayload
                        {
                            ContentType = ClipboardContentType.Image,
                            ImagePngBytes = bytes,
                            ImageWidth = bitmap.PixelSize.Width,
                            ImageHeight = bitmap.PixelSize.Height
                        };
                    }
                }

                var text = await tryGetTextAsync();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    IReadOnlyList<ClipboardFormatData> richFormats = Array.Empty<ClipboardFormatData>();
                    try
                    {
                        richFormats = _richFormatService.ReadRichFormats();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(new EventId(2050, "OptionalRichFormatCaptureFailed"), "Optional rich format capture failed ({ErrorMessage}); proceeding with plain text.", ex.Message);
                    }

                    return new ClipboardPayload
                    {
                        ContentType = ClipboardContentType.Text,
                        TextContent = text,
                        AdditionalFormats = richFormats
                    };
                }

                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (attempt < 3)
            {
                _logger.LogDebug(new EventId(2051, "AvaloniaClipboardReadRetry"), "Clipboard read attempt {Attempt} failed ({ExceptionType}: {ErrorMessage}); retrying.", attempt + 1, ex.GetType().Name, ex.Message);
                await wait(50 * (attempt + 1), ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(new EventId(2052, "AvaloniaClipboardReadFailed"), ex, "Clipboard read failed after retries.");
                return null;
            }
        }

        return null;
    }

    public Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
        => WriteAsync(entry, imageBytes, richFormats: null, asPlainText: false, ct);

    public async Task<bool> WriteAsync(
        ClipboardEntry entry,
        byte[]? imageBytes,
        IReadOnlyList<ClipboardFormatData>? richFormats,
        bool asPlainText,
        CancellationToken ct = default)
    {
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var topLevel = _topLevelProvider();
            var clipboard = topLevel?.Clipboard;
            if (clipboard is null)
            {
                return false;
            }

            try
            {
                switch (entry.ContentType)
                {
                    case ClipboardContentType.Text:
                        if (entry.TextContent is null)
                        {
                            return false;
                        }

                        if (!asPlainText && richFormats is { Count: > 0 })
                        {
                            var richWritten = false;
                            try
                            {
                                richWritten = _richFormatService.TryWriteTextWithRichFormats(entry.TextContent, richFormats);
                            }
                            catch (Exception ex)
                            {
                                _logger.LogDebug(new EventId(2053, "AvaloniaRichFormatFallback"), ex, "Rich format write threw; falling back to plain text for entry #{EntryId}.", entry.Id);
                            }

                            if (richWritten)
                            {
                                return true;
                            }
                        }

                        await clipboard.SetTextAsync(entry.TextContent);
                        await clipboard.FlushAsync();
                        return true;

                    case ClipboardContentType.Image:
                        if (imageBytes is null || imageBytes.Length == 0)
                        {
                            return false;
                        }

                        using (var ms = new MemoryStream(imageBytes))
                        using (var bitmap = new Bitmap(ms))
                        {
                            await clipboard.SetBitmapAsync(bitmap);
                            await clipboard.FlushAsync();
                        }

                        return true;

                    case ClipboardContentType.Files:
                        {
                            var storageProvider = topLevel!.StorageProvider;
                            var items = new List<IStorageItem>();
                            foreach (var path in entry.FilePaths)
                            {
                                if (File.Exists(path))
                                {
                                    var file = await storageProvider.TryGetFileFromPathAsync(path);
                                    if (file is not null) items.Add(file);
                                }
                                else if (Directory.Exists(path))
                                {
                                    var folder = await storageProvider.TryGetFolderFromPathAsync(path);
                                    if (folder is not null) items.Add(folder);
                                }
                            }

                            if (items.Count > 0)
                            {
                                await clipboard.SetFilesAsync(items);
                                await clipboard.FlushAsync();
                                return true;
                            }

                            // Fallback to paths as text if files were moved/deleted
                            if (!string.IsNullOrWhiteSpace(entry.TextContent))
                            {
                                await clipboard.SetTextAsync(entry.TextContent);
                                await clipboard.FlushAsync();
                                return true;
                            }

                            return false;
                        }

                    default:
                        return false;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(new EventId(2054, "AvaloniaClipboardWriteFailed"), ex, "Clipboard write failed for entry #{EntryId} ({ContentType}).", entry.Id, entry.ContentType);
                return false;
            }
        });
    }
}
