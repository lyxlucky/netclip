using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;

namespace NetClip.App.Services;

public sealed class AvaloniaClipboardGateway : IClipboardGateway
{
    private Func<TopLevel?> _topLevelProvider;

    public AvaloniaClipboardGateway()
    {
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

            // Retry briefly in case another process still holds the Windows clipboard lock
            for (var attempt = 0; attempt < 4; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var files = await clipboard.TryGetFilesAsync();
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
                                FilePaths = paths
                            };
                        }
                    }

                    using var bitmap = await clipboard.TryGetBitmapAsync();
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

                    var text = await clipboard.TryGetTextAsync();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return new ClipboardPayload
                        {
                            ContentType = ClipboardContentType.Text,
                            TextContent = text
                        };
                    }

                    return null;
                }
                catch (Exception) when (attempt < 3)
                {
                    await Task.Delay(50 * (attempt + 1), ct);
                }
                catch
                {
                    return null;
                }
            }

            return null;
        });
    }

    public async Task<bool> WriteAsync(ClipboardEntry entry, byte[]? imageBytes = null, CancellationToken ct = default)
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
            catch
            {
                return false;
            }
        });
    }
}
