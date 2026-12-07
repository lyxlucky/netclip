using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using NetClip.App.ViewModels;
using NetClip.Core.Models;

namespace NetClip.App.Services;

/// <summary>
/// Builds Avalonia 12 drag-and-drop payloads so clipboard entries can be dragged
/// either onto external apps (as text / PNG image file / file list) or onto NetClip's
/// left-sidebar custom groups.
/// </summary>
public static class ClipboardDragDropHelper
{
    public static readonly DataFormat<string> EntryIdFormat =
        DataFormat.CreateStringApplicationFormat("netclip-entry-id");

    public static async Task StartEntryDragAsync(
        TopLevel? topLevel,
        PointerPressedEventArgs triggerEvent,
        ClipboardEntryViewModel entry)
    {
        var dataTransfer = await BuildEntryDataTransferAsync(topLevel, entry);
        await DragDrop.DoDragDropAsync(triggerEvent, dataTransfer, DragDropEffects.Copy | DragDropEffects.Move);
    }

    internal static async Task<DataTransfer> BuildEntryDataTransferAsync(
        TopLevel? topLevel,
        ClipboardEntryViewModel entry)
    {
        var dataTransfer = new DataTransfer();

        // Internal ID payload for dropping into sidebar custom groups
        var idItem = new DataTransferItem();
        idItem.Set(EntryIdFormat, entry.Id.ToString());
        dataTransfer.Add(idItem);

        // External drop payload: Files / Image PNG file / Text
        if (entry.ContentType == ClipboardContentType.Files && topLevel is not null)
        {
            var addedFiles = false;
            foreach (var path in entry.FilePaths)
            {
                IStorageItem? storageItem = null;
                if (File.Exists(path))
                {
                    storageItem = await topLevel.StorageProvider.TryGetFileFromPathAsync(path);
                }
                else if (Directory.Exists(path))
                {
                    storageItem = await topLevel.StorageProvider.TryGetFolderFromPathAsync(path);
                }

                if (storageItem is not null)
                {
                    var fileItem = new DataTransferItem();
                    fileItem.Set(DataFormat.File, storageItem);
                    dataTransfer.Add(fileItem);
                    addedFiles = true;
                }
            }

            if (!addedFiles && !string.IsNullOrWhiteSpace(entry.FullText))
            {
                var textItem = new DataTransferItem();
                textItem.Set(DataFormat.Text, entry.FullText);
                dataTransfer.Add(textItem);
            }
        }
        else if (entry.ContentType == ClipboardContentType.Image &&
                 topLevel is not null &&
                 !string.IsNullOrWhiteSpace(entry.FullImagePath) &&
                 File.Exists(entry.FullImagePath))
        {
            var imgFile = await topLevel.StorageProvider.TryGetFileFromPathAsync(entry.FullImagePath);
            if (imgFile is not null)
            {
                var fileItem = new DataTransferItem();
                fileItem.Set(DataFormat.File, imgFile);
                dataTransfer.Add(fileItem);
            }
        }
        else if (!string.IsNullOrEmpty(entry.FullText))
        {
            var textItem = new DataTransferItem();
            textItem.Set(DataFormat.Text, entry.FullText);
            dataTransfer.Add(textItem);
        }

        return dataTransfer;
    }

    public static bool TryReadDraggedEntryId(DragEventArgs e, out long entryId)
    {
        entryId = 0;
        var raw = e.DataTransfer.TryGetValue(EntryIdFormat);
        return !string.IsNullOrWhiteSpace(raw) && long.TryParse(raw, out entryId);
    }
}
