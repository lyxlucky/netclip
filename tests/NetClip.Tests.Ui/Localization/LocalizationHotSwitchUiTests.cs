using System.Collections.Concurrent;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Logging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Localization;

[CollectionDefinition("LocalizationGlobal", DisableParallelization = true)]
public sealed class LocalizationGlobalUiCollectionDefinition;

[Trait(TestCategories.Key, TestCategories.Ui)]
[Collection("LocalizationGlobal")]
public sealed class LocalizationHotSwitchUiTests
{
    [AvaloniaFact]
    public async Task SettingsWindow_LiveLanguagePreview_HotSwitchesAllControlsPreservesSelectedIndex_AndRevertsOnDiscard()
    {
        Loc.ApplyLanguage(AppLanguage.ZhCn);
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("I18nSettingsHotSwitch");
        await ws.HistoryService.UpdateSettingsAsync(ws.HistoryService.CurrentSettings with
        {
            Language = AppLanguage.ZhCn,
            TrayLeftClickAction = TrayLeftClickAction.OpenQuickPaste
        });

        using var settingsVm = ws.CreateSettingsViewModel();

        var previousSink = Logger.Sink;
        var captureSink = new BindingWarningCaptureSink();
        Logger.Sink = captureSink;

        var window = new SettingsWindow(settingsVm);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            window.Title.Should().Be("全局设置与规则中心 — NetClip");
            settingsVm.SelectedLanguageIndex.Should().Be(1);
            settingsVm.SelectedTrayLeftClickActionIndex.Should().Be(1);
            settingsVm.TrayLeftClickActionOptions[1].Label.Should().Be("打开快捷粘贴弹窗");

            // Hot-switch to English via Settings Language selector
            settingsVm.SelectedLanguageIndex = 2;
            Dispatcher.UIThread.RunJobs();

            Loc.EffectiveLanguage.Should().Be(AppLanguage.EnUs);
            window.Title.Should().Be("Settings & Rules — NetClip");
            settingsVm.SelectedTrayLeftClickActionIndex.Should().Be(1,
                "ComboBox SelectedIndex must be preserved across live language hot-switches");
            settingsVm.TrayLeftClickActionOptions[1].Label.Should().Be("Open Quick Paste Popup");

            // Visit every tab in English to ensure zero layout/binding issues
            foreach (var tabKey in SettingsViewModel.OrderedTabKeys)
            {
                settingsVm.SelectTabCommand.Execute(tabKey);
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame().Should().NotBeNull();
            }

            // Close without saving -> live language preview must revert back to saved zh-CN
            settingsVm.RevertLivePreviewIfUnsaved();
            Dispatcher.UIThread.RunJobs();

            Loc.EffectiveLanguage.Should().Be(AppLanguage.ZhCn);
            window.Title.Should().Be("全局设置与规则中心 — NetClip");
            settingsVm.TrayLeftClickActionOptions[1].Label.Should().Be("打开快捷粘贴弹窗");

            window.Close();
            Dispatcher.UIThread.RunJobs();

            captureSink.Warnings.Should().BeEmpty(
                "hot-switching language across Settings tabs must produce zero Avalonia.Binding warnings");
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }

            Logger.Sink = previousSink;
            Loc.ApplyLanguage(AppLanguage.ZhCn);
        }
    }

    [AvaloniaFact]
    public async Task OnboardingWindow_LanguageSwitcher_UpdatesLiveAndPersistsOnFinish()
    {
        Loc.ApplyLanguage(AppLanguage.ZhCn);
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("I18nOnboardingSwitch");
        var lanSync = SubstituteFactory.CreateLanSyncService();

        using var vm = new OnboardingViewModel(ws.HistoryService, ws.StartupService, lanSync, ws.DataTransferService);
        var window = new OnboardingWindow(vm);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            window.Title.Should().Be(Loc.T(LKeys.Onboarding_Title));

            vm.SelectedLanguageIndex = 2; // English (en-US)
            Dispatcher.UIThread.RunJobs();

            Loc.EffectiveLanguage.Should().Be(AppLanguage.EnUs);
            window.Title.Should().Be(Loc.T(LKeys.Onboarding_Title));
            vm.LanguageOptions[0].Label.Should().Be("Follow System");
            window.CaptureRenderedFrame().Should().NotBeNull();

            // Finish onboarding -> persists AppLanguage.EnUs
            await vm.StartUsingNetClipCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            ws.HistoryService.CurrentSettings.Language.Should().Be(AppLanguage.EnUs);
            ws.HistoryService.CurrentSettings.HasCompletedOnboarding.Should().BeTrue();
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }

            Loc.ApplyLanguage(AppLanguage.ZhCn);
        }
    }

    [AvaloniaFact]
    public async Task Workbench_QuickPaste_TrayPopover_And_AboutDialog_HotSwitchBetweenZhAndEnCleanly()
    {
        Loc.ApplyLanguage(AppLanguage.ZhCn);
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("I18nMultiWindowHotSwitch");
        await ws.HistoryService.CreateManualTextClipAsync("Hello localization world");
        ws.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        await ws.HistoryService.CreateManualTextClipAsync(@"$$E = mc^2$$");

        using var mainVm = ws.CreateMainWindowViewModel();
        mainVm.AttachFluentServices(SubstituteFactory.CreateLanSyncService(isRunning: true));
        await mainVm.RefreshAsync();
        using var trayVm = new TrayPopoverViewModel(
            ws.HistoryService,
            ws.ImageStorage,
            SubstituteFactory.CreateLanSyncService(isRunning: true),
            SubstituteFactory.CreateAppUpdateService("1.0.0", hasUpdate: true, "1.3.0"),
            uiPost: action => Dispatcher.UIThread.Post(action),
            timeProvider: ws.TimeProvider);
        await trayVm.RefreshAsync();
        using var aboutVm = new AboutViewModel(SubstituteFactory.CreateAppUpdateService("1.0.0", hasUpdate: true, "1.3.0"));

        var mainWindow = new MainWindow(mainVm, ws.ForegroundWindowService, ws.DataTransferService);
        var quickPaste = new QuickPasteWindow(mainVm, ws.ForegroundWindowService, ws.HistoryService);
        var trayPopover = new TrayPopoverWindow(trayVm, ws.ForegroundWindowService);
        var aboutDialog = new AboutDialog(aboutVm);

        try
        {
            mainWindow.Show();
            quickPaste.Show();
            trayPopover.Show();
            aboutDialog.Show();
            Dispatcher.UIThread.RunJobs();

            // Verify initial zh-CN state across all 4 windows
            mainWindow.Title.Should().Be("NetClip 主窗口");
            quickPaste.Title.Should().Be("NetClip 快捷粘贴");
            trayPopover.Title.Should().Be("NetClip 托盘菜单");
            aboutDialog.Title.Should().Be("关于 NetClip");
            trayVm.TrayStatusHeaderTitle.Should().Be("NetClip 自动记录中");
            mainVm.MonitoringToggleLabel.Should().Be("自动记录中 (点击暂停)");
            mainVm.QuickPasteFooterStatus.Should().Be("自动记录中");
            mainVm.LanSidebarBadgeText.Should().Be("已加密");
            mainVm.Entries.Should().Contain(e => e.ShortFormatBadge == "公式");
            trayVm.RecentClips.Should().Contain(c => c.TypeLabel == "公式");

            // Hot-switch to en-US while all 4 windows are live and visible
            Loc.ApplyLanguage(AppLanguage.EnUs);
            Dispatcher.UIThread.RunJobs();

            mainWindow.Title.Should().Be("NetClip Main Window");
            quickPaste.Title.Should().Be("NetClip Quick Paste");
            trayPopover.Title.Should().Be("NetClip Tray Menu");
            aboutDialog.Title.Should().Be("About NetClip");
            trayVm.TrayStatusHeaderTitle.Should().Be("NetClip Recording");
            mainVm.MonitoringToggleLabel.Should().Be("Recording (Pause)");
            mainVm.QuickPasteFooterStatus.Should().Be("Auto-recording");
            mainVm.LanSidebarBadgeText.Should().Be("Encrypted");
            mainVm.Entries.Should().Contain(e => e.ShortFormatBadge == "Formula");
            trayVm.RecentClips.Should().Contain(c => c.TypeLabel == "Formula");

            mainWindow.CaptureRenderedFrame().Should().NotBeNull();
            quickPaste.CaptureRenderedFrame().Should().NotBeNull();
            trayPopover.CaptureRenderedFrame().Should().NotBeNull();
            aboutDialog.CaptureRenderedFrame().Should().NotBeNull();

            // Verify {loc:Tr ...} TextBlocks inside WorkbenchView also updated live
            var workbenchTexts = mainWindow.GetVisualDescendants()
                .OfType<TextBlock>()
                .Select(t => t.Text)
                .Where(t => !string.IsNullOrEmpty(t))
                .ToList();
            workbenchTexts.Should().Contain("NetClip Main Window");
            workbenchTexts.Should().Contain("New Clip");
            workbenchTexts.Should().NotContain("AES-256");

            // Hot-switch back to zh-CN
            Loc.ApplyLanguage(AppLanguage.ZhCn);
            Dispatcher.UIThread.RunJobs();

            mainWindow.Title.Should().Be("NetClip 主窗口");
            quickPaste.Title.Should().Be("NetClip 快捷粘贴");
            trayPopover.Title.Should().Be("NetClip 托盘菜单");
            aboutDialog.Title.Should().Be("关于 NetClip");
            mainVm.Entries.Should().Contain(e => e.ShortFormatBadge == "公式");
            trayVm.RecentClips.Should().Contain(c => c.TypeLabel == "公式");
        }
        finally
        {
            aboutDialog.Close();
            trayPopover.AllowFinalClose();
            trayPopover.Close();
            quickPaste.AllowFinalClose();
            quickPaste.Close();
            mainWindow.AllowFinalClose();
            mainWindow.Close();
            Dispatcher.UIThread.RunJobs();
            Loc.ApplyLanguage(AppLanguage.ZhCn);
        }
    }

    private sealed class BindingWarningCaptureSink : ILogSink
    {
        public ConcurrentQueue<string> Warnings { get; } = new();

        public bool IsEnabled(LogEventLevel level, string area)
            => level >= LogEventLevel.Warning && string.Equals(area, LogArea.Binding, StringComparison.Ordinal);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
            => Warnings.Enqueue(messageTemplate);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
            => Warnings.Enqueue(string.Format(messageTemplate, propertyValues));
    }
}
