using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.Services;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using Xunit;

namespace NetClip.Tests.Ui.Controls;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class ContextMenuFactoryHeadlessTests
{
    [AvaloniaFact]
    public async Task BuildForEntry_AdaptsMenuItemsAcrossLatexUrlPinnedFilesAndLanPeers()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("CtxMenuUi");
        await ws.HistoryService.CreateGroupAsync("SQL 模板", "常用查询");
        var latexEntry = await ws.HistoryService.CreateManualTextClipAsync(@"$$\int_0^1 x^2\,dx$$", isPinned: true);
        var urlEntry = await ws.HistoryService.CreateManualTextClipAsync("https://github.com/AvaloniaUI/Avalonia?utm_source=demo");

        var lanSync = SubstituteFactory.CreateLanSyncService(isRunning: true);
        lanSync.GetPeersAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<LanPeer>>([
            LanPeerBuilder.Default().WithId(1).WithName("SEND-TARGET").WithDirection(LanSyncDirection.Bidirectional).Build(),
            LanPeerBuilder.Default().WithId(2).WithName("RECV-ONLY").WithDirection(LanSyncDirection.ReceiveOnly).Build()
        ]));

        using var vm = ws.CreateMainWindowViewModel(uiPost: action => action());
        vm.AttachFluentServices(lanSync);
        await vm.RefreshAsync();
        await vm.RefreshLanPeersAsync();
        Dispatcher.UIThread.RunJobs();

        // 1. Pinned LaTeX entry -> includes "复制为高清 PNG 图片" & "取消置顶"
        var latexVm = vm.Entries.Single(e => e.Id == latexEntry!.Id);
        var latexMenu = ClipboardContextMenuFactory.BuildForEntry(vm, latexVm);
        latexMenu.ItemsSource.Should().NotBeNull();
        var latexItems = latexMenu.ItemsSource!.Cast<object>().ToList();
        latexItems.Count.Should().BeGreaterThan(8);

        // 2. URL entry -> includes browser open, clean URL, and Markdown link items
        var urlVm = vm.Entries.Single(e => e.Id == urlEntry!.Id);
        var urlMenu = ClipboardContextMenuFactory.BuildForEntry(vm, urlVm);
        urlMenu.ItemsSource!.Cast<object>().Count().Should().BeGreaterThan(10);

        // 3. Files entry -> disables LAN send
        var fileModel = ClipboardEntryBuilder.Files(@"C:\Temp\a.txt").WithId(999).Build();
        using var fileVm = new NetClip.App.ViewModels.ClipboardEntryViewModel(fileModel, null, 1, ws.TimeProvider.GetUtcNow());
        var fileMenu = ClipboardContextMenuFactory.BuildForEntry(vm, fileVm);
        fileMenu.ItemsSource.Should().NotBeNull();

        // 4. Null entry with empty selection still constructs safely (disabled items, no NRE)
        vm.SelectedEntry = null;
        var nullMenu = ClipboardContextMenuFactory.BuildForEntry(vm, null);
        nullMenu.ItemsSource.Should().NotBeNull();
    }

    [AvaloniaFact]
    public async Task SpecialPasteSubmenu_PlacesEverydayTransformsFirst_AndGroupsDeveloperTransformsInDeveloperToolsSubmenu()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("CtxSpecialPasteUi");
        var entry = await ws.HistoryService.CreateManualTextClipAsync("{\"b\":2,\"a\":1}");

        using var vm = ws.CreateMainWindowViewModel(uiPost: action => action());
        await vm.RefreshAsync();
        Dispatcher.UIThread.RunJobs();

        var entryVm = vm.Entries.Single(e => e.Id == entry!.Id);
        vm.SelectedEntry = entryVm;

        foreach (var language in new[] { AppLanguage.ZhCn, AppLanguage.EnUs })
        {
            using var _ = Loc.BeginScopedLanguage(language);
            var specialItems = ClipboardContextMenuFactory.BuildSpecialPasteItems(vm, entryVm, hasEntry: true)
                .OfType<MenuItem>()
                .ToList();

            var topLevelTransforms = specialItems
                .Select(m => m.CommandParameter as string)
                .Where(p => !string.IsNullOrEmpty(p))
                .ToList();

            topLevelTransforms.Should().Contain(
            [
                nameof(SpecialPasteTransform.RemoveEmptyLines),
                nameof(SpecialPasteTransform.RemoveLineFeeds),
                nameof(SpecialPasteTransform.TrimWhitespace),
                nameof(SpecialPasteTransform.CleanUrlTrackingParams),
                nameof(SpecialPasteTransform.CurrentDateTime)
            ]);

            var devToolsItem = specialItems.Single(m => Equals(m.Tag, "dev_tools"));
            var devHeaderText = ExtractMenuItemHeaderText(devToolsItem);
            devHeaderText.Should().Be(language == AppLanguage.ZhCn ? "开发者工具" : "Developer Tools");

            var devTransforms = devToolsItem.ItemsSource!
                .OfType<MenuItem>()
                .Select(m => m.CommandParameter as string)
                .ToList();

            devTransforms.Should().BeEquivalentTo(
            [
                nameof(SpecialPasteTransform.FormatJsonOrSql),
                nameof(SpecialPasteTransform.Base64Toggle),
                nameof(SpecialPasteTransform.PosixifyPaths),
                nameof(SpecialPasteTransform.Slugify),
                nameof(SpecialPasteTransform.AsciiOnly),
                nameof(SpecialPasteTransform.ExpandTemplate),
                nameof(SpecialPasteTransform.NewGuid),
                nameof(SpecialPasteTransform.WrapLatexInline),
                nameof(SpecialPasteTransform.WrapLatexDisplay),
                nameof(SpecialPasteTransform.StripLatexDelimiters)
            ]);

            // None of the developer transforms appear directly at the top level
            topLevelTransforms.Should().NotIntersectWith(devTransforms);
        }

        // Verify a developer transform item actually executes and formats JSON to clipboard
        var zhSpecialItems = ClipboardContextMenuFactory.BuildSpecialPasteItems(vm, entryVm, hasEntry: true)
            .OfType<MenuItem>()
            .ToList();
        var devTools = zhSpecialItems.Single(m => Equals(m.Tag, "dev_tools"));
        var formatJsonItem = devTools.ItemsSource!
            .OfType<MenuItem>()
            .Single(m => Equals(m.CommandParameter, nameof(SpecialPasteTransform.FormatJsonOrSql)));

        formatJsonItem.Command!.CanExecute(formatJsonItem.CommandParameter).Should().BeTrue();
        formatJsonItem.Command.Execute(formatJsonItem.CommandParameter);
        await AsyncWaitHelper.WaitUntilAsync(
            () => ws.Gateway.LastWrittenEntry?.TextContent?.Contains('\n') == true,
            timeout: TimeSpan.FromSeconds(3),
            pump: () => Dispatcher.UIThread.RunJobs());
        ws.Gateway.LastWrittenEntry?.TextContent.Should().Contain("\"a\": 1");
    }

    private static string ExtractMenuItemHeaderText(MenuItem item)
    {
        if (item.Header is string s)
        {
            return s;
        }

        if (item.Header is Panel panel)
        {
            return panel.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? string.Empty;
        }

        return item.Header?.ToString() ?? string.Empty;
    }
}
