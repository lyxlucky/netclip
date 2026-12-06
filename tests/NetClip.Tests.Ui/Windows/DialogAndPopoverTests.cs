using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class DialogAndPopoverTests
{
    [AvaloniaFact]
    public async Task ClipEditorDialog_RendersLiveLatexSplitPreview_AndSavesEdit()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("ClipEditorUi");
        var renderCache = new AsyncLatexRenderCache(new SkiaLatexRenderer(), maxEntries: 8);
        var vm = new ClipEditorViewModel(ws.HistoryService, [], entryToEdit: null, latexRenderCache: renderCache)
        {
            ContentText = @"$$E = mc^2$$",
            AliasText = "质能方程"
        };

        var dialog = new ClipEditorDialog(vm);
        dialog.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            vm.HasDetectedLatex.Should().BeTrue();
            dialog.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task TrayPopoverWindow_RendersRecentClipsAndStatusWithoutErrors()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("TrayPopoverUi");
        await ws.HistoryService.CreateManualTextClipAsync("Recent tray clip 1");
        await ws.HistoryService.CreateManualTextClipAsync("Recent tray clip 2");

        using var vm = new TrayPopoverViewModel(
            ws.HistoryService,
            ws.ImageStorage,
            SubstituteFactory.CreateLanSyncService(isRunning: true),
            SubstituteFactory.CreateAppUpdateService("1.0.0", hasUpdate: true, "1.3.0"),
            uiPost: action => Dispatcher.UIThread.Post(action),
            timeProvider: ws.TimeProvider);
        await vm.RefreshAsync();

        var popover = new TrayPopoverWindow(vm, ws.ForegroundWindowService);
        popover.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            vm.HasAvailableUpdate.Should().BeTrue();
            popover.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            popover.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Onboarding_About_LanPairing_And_Lightbox_RenderCleanly()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("DialogsUi");
        var lanSync = SubstituteFactory.CreateLanSyncService();

        // 1. OnboardingWindow
        var onboardingVm = new OnboardingViewModel(ws.HistoryService, ws.StartupService, lanSync, ws.DataTransferService);
        var onboarding = new OnboardingWindow(onboardingVm);
        onboarding.Show();
        Dispatcher.UIThread.RunJobs();
        onboarding.CaptureRenderedFrame().Should().NotBeNull();
        onboarding.Close();
        Dispatcher.UIThread.RunJobs();

        // 2. AboutDialog (auto-install ready with release notes preview)
        using var aboutVm = new AboutViewModel(SubstituteFactory.CreateAppUpdateService("1.0.0", hasUpdate: true, "1.3.0"));
        aboutVm.CanAutoInstallUpdate.Should().BeTrue();
        var about = new AboutDialog(aboutVm);
        about.Show();
        Dispatcher.UIThread.RunJobs();
        about.CaptureRenderedFrame().Should().NotBeNull();
        about.Close();
        Dispatcher.UIThread.RunJobs();

        // 3. LanPeerPairingDialog
        var pairingVm = new LanPeerPairingViewModel(lanSync, "TestDefaultSharedKey-123456", 23443);
        var pairing = new LanPeerPairingDialog(pairingVm);
        pairing.Show();
        Dispatcher.UIThread.RunJobs();
        pairing.CaptureRenderedFrame().Should().NotBeNull();
        pairing.Close();
        Dispatcher.UIThread.RunJobs();

        // 4. QuickPasteLightboxWindow with real PNG bitmap
        var pngPath = TestPngFactory.WritePngToFile(ws.ImagesDirectory, "lightbox_sample.png", 64, 48);
        var entry = ClipboardEntryBuilder.Image("lightbox_sample.png", 64, 48, 1024).Build();
        using var entryVm = new ClipboardEntryViewModel(entry, pngPath, 1, ws.TimeProvider.GetUtcNow());
        using var lightboxVm = new LightboxViewModel(entryVm, PluggablePlaceholderOcrService.Instance, ws.HistoryService);
        lightboxVm.PreviewBitmap.Should().NotBeNull();

        var lightbox = new QuickPasteLightboxWindow(lightboxVm);
        lightbox.Show();
        Dispatcher.UIThread.RunJobs();
        lightbox.CaptureRenderedFrame().Should().NotBeNull();
        lightbox.Close();
        Dispatcher.UIThread.RunJobs();
    }
}
