using Avalonia.Platform.Storage;
using AwesomeAssertions;
using NetClip.App.Services;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.AppOrchestration;

[Trait(TestCategories.Key, TestCategories.Unit)]
[Trait(TestCategories.Key, TestCategories.Security)]
public sealed class ShellFileHelperAndGatewayTests : IDisposable
{
    private readonly string _tempDir;

    public ShellFileHelperAndGatewayTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"NetClip_ShellGw_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    // =========================================================================
    // 1. ShellFileHelper — Path Validation, Fault Containment & ArgumentList Safety
    // =========================================================================

    [Fact]
    public void ShellFileHelper_RejectsNullControlCharsInvalidPathsAndMissingDirectories_WithoutThrowing()
    {
        // Control characters / NUL bytes / empty strings must never throw Path.GetFullPath exceptions
        string?[] hostilePaths = [null, "", "   ", "C:\\bad\0path\\a.txt", "C:\\line\nbreak\\a.txt", "C:\\cr\rpath"];
        foreach (var bad in hostilePaths)
        {
            ShellFileHelper.RevealInExplorer(bad, out var revealErr).Should().BeFalse();
            revealErr.Should().NotBeNullOrWhiteSpace();

            ShellFileHelper.OpenDirectory(bad ?? string.Empty, out var openErr).Should().BeFalse();
            openErr.Should().NotBeNullOrWhiteSpace();
        }

        // Non-existent directory must be rejected cleanly by OpenDirectory without launching explorer.exe
        var missingDir = Path.Combine(_tempDir, "does_not_exist_dir", "nested");
        ShellFileHelper.OpenDirectory(missingDir, out var missingErr).Should().BeFalse();
        missingErr.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ShellFileHelper_TryBuildStartInfos_UsesArgumentListSafelyAcrossPlatformsAndParentFallback()
    {
        var sampleFile = Path.Combine(_tempDir, "clip sample file.txt");
        File.WriteAllText(sampleFile, "demo");

        // 1. Windows reveal uses /select,"<fullPath>"
        ShellFileHelper.TryBuildRevealStartInfo(sampleFile, isWindows: true, isMacOs: false, out var winPsi, out _)
            .Should().BeTrue();
        winPsi!.FileName.Should().Be("explorer.exe");
        winPsi.Arguments.Should().Be($"/select,\"{sampleFile}\"");

        // 2. macOS reveal uses ArgumentList (no shell/quote concatenation)
        ShellFileHelper.TryBuildRevealStartInfo(sampleFile, isWindows: false, isMacOs: true, out var macPsi, out _)
            .Should().BeTrue();
        macPsi!.FileName.Should().Be("open");
        macPsi.UseShellExecute.Should().BeFalse();
        macPsi.Arguments.Should().BeEmpty();
        macPsi.ArgumentList.Should().Equal("-R", sampleFile);

        // 3. Linux reveal uses ArgumentList with parent directory
        ShellFileHelper.TryBuildRevealStartInfo(sampleFile, isWindows: false, isMacOs: false, out var linuxPsi, out _)
            .Should().BeTrue();
        linuxPsi!.FileName.Should().Be("xdg-open");
        linuxPsi.UseShellExecute.Should().BeFalse();
        linuxPsi.Arguments.Should().BeEmpty();
        linuxPsi.ArgumentList.Should().Equal(_tempDir);

        // 4. Missing file whose parent directory exists falls back cleanly to OpenDirectory via ArgumentList
        var missingChild = Path.Combine(_tempDir, "deleted.txt");
        ShellFileHelper.TryBuildRevealStartInfo(missingChild, isWindows: true, isMacOs: false, out var fallbackPsi, out _)
            .Should().BeTrue();
        fallbackPsi!.FileName.Should().Be("explorer.exe");
        fallbackPsi.UseShellExecute.Should().BeFalse();
        fallbackPsi.ArgumentList.Should().Equal(_tempDir);
    }

    // =========================================================================
    // 2. AvaloniaClipboardGateway — Files LAN Guard & Cancellation Propagation
    // =========================================================================

    [Fact]
    public async Task AvaloniaClipboardGateway_FilesPayload_SetsAllowLanBroadcastFalse_AndDeduplicatesPaths()
    {
        var file1 = Substitute.For<IStorageItem>();
        file1.Path.Returns(new Uri("file:///C:/temp/report.pdf"));
        var file2 = Substitute.For<IStorageItem>();
        file2.Path.Returns(new Uri("file:///C:/temp/REPORT.PDF"));

        var gateway = new AvaloniaClipboardGateway();
        var payload = await gateway.ReadFromClipboardCoreAsync(
            () => Task.FromResult<IStorageItem[]?>([file1, file2]),
            () => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null),
            () => Task.FromResult<string?>(null),
            CancellationToken.None,
            (_, _) => Task.CompletedTask);

        payload.Should().NotBeNull();
        payload!.ContentType.Should().Be(ClipboardContentType.Files);
        payload.FilePaths.Should().HaveCount(1);
        payload.AllowLanBroadcast.Should().BeFalse("local file paths must never be broadcast over LAN sync");
    }

    [Fact]
    public async Task AvaloniaClipboardGateway_ReadFromClipboardAsync_PropagatesCancellation_RetriesTransientErrors_AndSurvivesRichFormatFailure()
    {
        // 1. OperationCanceledException on 4th/final attempt MUST propagate (never swallowed as null)
        var attempts = 0;
        var gateway = new AvaloniaClipboardGateway();
        var act = async () => await gateway.ReadFromClipboardCoreAsync(
            () =>
            {
                attempts++;
                return attempts < 4
                    ? Task.FromException<IStorageItem[]?>(new IOException("clipboard busy"))
                    : Task.FromException<IStorageItem[]?>(new OperationCanceledException("cancelled on final attempt"));
            },
            () => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null),
            () => Task.FromResult<string?>(null),
            CancellationToken.None,
            (_, _) => Task.CompletedTask);
        await act.Should().ThrowAsync<OperationCanceledException>();
        attempts.Should().Be(4);

        // 2. Exhausted transient errors return null and log warning
        using var logs = new TestInMemoryLoggerProvider();
        var loggedGw = new AvaloniaClipboardGateway(logger: logs.CreateLogger<AvaloniaClipboardGateway>());
        var failed = await loggedGw.ReadFromClipboardCoreAsync(
            () => Task.FromException<IStorageItem[]?>(new IOException("locked")),
            () => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null),
            () => Task.FromResult<string?>(null),
            CancellationToken.None,
            (_, _) => Task.CompletedTask);
        failed.Should().BeNull();
        logs.Entries.Should().Contain(e => e.EventId.Id == 2052);

        // 3. Text capture succeeds even if optional IRichClipboardFormatService throws
        var throwingRich = Substitute.For<IRichClipboardFormatService>();
        throwingRich.ReadRichFormats().Returns(_ => throw new InvalidOperationException("rich boom"));
        var textGw = new AvaloniaClipboardGateway(throwingRich, logs.CreateLogger<AvaloniaClipboardGateway>());
        var textPayload = await textGw.ReadFromClipboardCoreAsync(
            () => Task.FromResult<IStorageItem[]?>(null),
            () => Task.FromResult<Avalonia.Media.Imaging.Bitmap?>(null),
            () => Task.FromResult<string?>("plain text survives"),
            CancellationToken.None,
            (_, _) => Task.CompletedTask);
        textPayload.Should().NotBeNull();
        textPayload!.ContentType.Should().Be(ClipboardContentType.Text);
        textPayload.TextContent.Should().Be("plain text survives");
        textPayload.AdditionalFormats.Should().BeEmpty();
    }
}
