using System.Collections.Concurrent;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Logging;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.Core.Models;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Windows;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class SettingsWindowTests
{
    [AvaloniaFact]
    public async Task SettingsWindow_SwitchingCachedTabsWithPopulatedLists_ProducesZeroAvaloniaBindingWarnings()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("SettingsBindingZeroWarn");
        using var settingsVm = ws.CreateSettingsViewModel();

        // Populate every ItemsControl that binds to $parent[UserControl].DataContext.*
        settingsVm.RecentSourceApps.Add("Code.exe");
        settingsVm.RecentSourceApps.Add("WindowsTerminal.exe");
        settingsVm.RecentSourceApps.Add("chrome.exe");
        settingsVm.IgnoredApps.Add("1Password.exe");
        settingsVm.CustomPasteRules.Add(new AppPasteRuleViewModel(
            new AppPasteRule("wezterm-gui", PasteShortcutStyle.CtrlShiftV)));
        settingsVm.UrlPreviewIgnoredDomains.Add("*.corp.local");
        settingsVm.AutoRules.Add(new AutoRuleViewModel(new AutoRule
        {
            Id = 1,
            Name = "Code Rule",
            ConditionType = AutoRuleConditionType.Regex,
            Pattern = "public class",
            TargetGroupId = 1,
            TargetGroupName = "工作组",
            IsEnabled = true
        }));
        settingsVm.LanPeers.Add(new LanPeer
        {
            Id = 1,
            DeviceName = "Peer-A",
            Host = "192.168.1.42",
            Port = 23443,
            IsEnabled = true
        });

        var previousSink = Logger.Sink;
        var captureSink = new BindingWarningCaptureSink();
        Logger.Sink = captureSink;

        var window = new SettingsWindow(settingsVm);
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            // Visit all 7 tabs twice so every cached tab is attached, detached, and re-attached
            for (var round = 0; round < 2; round++)
            {
                foreach (var tabKey in SettingsViewModel.OrderedTabKeys)
                {
                    settingsVm.SelectTabCommand.Execute(tabKey);
                    Dispatcher.UIThread.RunJobs();
                    window.CaptureRenderedFrame().Should().NotBeNull();
                }
            }

            // Exercise all 4 progressive-disclosure OCR provider panels in Tab 7
            settingsVm.SelectTabCommand.Execute("ocr");
            foreach (var providerKey in new[] { "windows", "baidu", "tencent", "aliyun", "windows" })
            {
                settingsVm.SelectOcrProviderCommand.Execute(providerKey);
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame().Should().NotBeNull();
            }

            // Also mutate RecentSourceApps while privacy tab is detached (general tab active)
            settingsVm.SelectTabCommand.Execute("general");
            Dispatcher.UIThread.RunJobs();
            settingsVm.RecentSourceApps.Clear();
            settingsVm.RecentSourceApps.Add("pwsh.exe");
            Dispatcher.UIThread.RunJobs();

            // Switch back to privacy tab, mutate lists while actively mounted, and close
            settingsVm.SelectTabCommand.Execute("privacy");
            Dispatcher.UIThread.RunJobs();
            settingsVm.RecentSourceApps.Clear();
            settingsVm.RecentSourceApps.Add("rider64.exe");
            settingsVm.QuickAddCustomPasteRuleCommand.Execute("rider64.exe");
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();

            window.Close();
            Dispatcher.UIThread.RunJobs();

            captureSink.Warnings.Should().BeEmpty(
                "switching cached Settings tabs or closing SettingsWindow must not emit Avalonia.Binding null DataContext warnings");
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }

            Logger.Sink = previousSink;
        }
    }

    private sealed class BindingWarningCaptureSink : ILogSink
    {
        public ConcurrentQueue<string> Warnings { get; } = new();

        public bool IsEnabled(LogEventLevel level, string area) =>
            level >= LogEventLevel.Warning && string.Equals(area, LogArea.Binding, StringComparison.Ordinal);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
        {
            if (IsEnabled(level, area))
            {
                Warnings.Enqueue($"({source?.GetType().Name}) {messageTemplate}");
            }
        }

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (IsEnabled(level, area))
            {
                Warnings.Enqueue($"({source?.GetType().Name}) {messageTemplate} | Args=[{string.Join(", ", propertyValues)}]");
            }
        }
    }

    [AvaloniaFact]
    public async Task SettingsWindow_RendersAllSixTabsCleanly_TracksDirtyState_AndAppliesSettings()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("SettingsUi");
        using var settingsVm = ws.CreateSettingsViewModel();

        var window = new SettingsWindow(settingsVm);
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            // Render all 6 tabs sequentially to catch any missing DynamicResource or compiled binding error
            foreach (var tabKey in SettingsViewModel.OrderedTabKeys)
            {
                settingsVm.SelectTabCommand.Execute(tabKey);
                Dispatcher.UIThread.RunJobs();
                settingsVm.ActiveTab.Should().Be(tabKey);
                window.CaptureRenderedFrame().Should().NotBeNull();
            }

            // Mutate Appearance setting -> marks dirty -> ApplyOnly persists and clears dirty
            settingsVm.SelectTabCommand.Execute("appearance");
            Dispatcher.UIThread.RunJobs();
            settingsVm.ListFontSize = 18;
            settingsVm.HasUnsavedChanges.Should().BeTrue();

            await settingsVm.ApplyOnlyCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            settingsVm.HasUnsavedChanges.Should().BeFalse();
            ws.HistoryService.CurrentSettings.ListFontSize.Should().Be(18);
            window.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
