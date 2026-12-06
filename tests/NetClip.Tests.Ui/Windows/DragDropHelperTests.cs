using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AwesomeAssertions;
using NetClip.App.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class DragDropHelperTests
{
    [AvaloniaFact]
    public void TryReadDraggedEntryId_ParsesValidPayloadAndRejectsMissingOrInvalid()
    {
        var target = new Border();

        var validTransfer = new DataTransfer();
        var item = new DataTransferItem();
        item.Set(ClipboardDragDropHelper.EntryIdFormat, "12345");
        validTransfer.Add(item);

        var validArgs = new DragEventArgs(
            DragDrop.DropEvent,
            validTransfer,
            target,
            new Point(10, 10),
            KeyModifiers.None);

        ClipboardDragDropHelper.TryReadDraggedEntryId(validArgs, out var parsedId).Should().BeTrue();
        parsedId.Should().Be(12345L);

        var emptyArgs = new DragEventArgs(
            DragDrop.DropEvent,
            new DataTransfer(),
            target,
            new Point(10, 10),
            KeyModifiers.None);

        ClipboardDragDropHelper.TryReadDraggedEntryId(emptyArgs, out _).Should().BeFalse();

        var badTransfer = new DataTransfer();
        var badItem = new DataTransferItem();
        badItem.Set(ClipboardDragDropHelper.EntryIdFormat, "not-a-long");
        badTransfer.Add(badItem);

        var badArgs = new DragEventArgs(
            DragDrop.DropEvent,
            badTransfer,
            target,
            new Point(10, 10),
            KeyModifiers.None);

        ClipboardDragDropHelper.TryReadDraggedEntryId(badArgs, out _).Should().BeFalse();
    }
}
