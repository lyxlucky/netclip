using AwesomeAssertions;
using NetClip.App.ViewModels;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.TestKit.Builders;
using NetClip.TestKit.Fakes;
using NetClip.TestKit.Harness;
using NetClip.TestKit.Traits;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace NetClip.Tests.Coverage;

[Trait(TestCategories.Key, TestCategories.Integration)]
public sealed class ClipEditorAndAboutViewModelTests
{
    [Fact]
    public async Task ClipEditorViewModel_CoversCreateEditReadonlyTransformsInlineGroupAndErrorHandling()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("ClipEditorVm");
        var initialGroup = await ws.HistoryService.CreateGroupAsync("研发片段", "常用代码");

        // 1. Create mode + formatting transforms + inline group creation + SaveChanges
        var createVm = new ClipEditorViewModel(ws.HistoryService, [initialGroup]);
        createVm.IsCreateMode.Should().BeTrue();
        createVm.IsTextEditable.Should().BeTrue();
        createVm.DialogTitle.Should().Contain("新建");
        createVm.AvailableGroups.Should().HaveCount(2);

        // Blank transforms are no-op
        createVm.WrapWithDisplayLatexCommand.Execute(null);
        createVm.FormatSqlOrJsonCommand.Execute(null);
        createVm.RemoveEmptyLinesCommand.Execute(null);
        createVm.ToggleBase64Command.Execute(null);

        createVm.ContentText = "{\"b\":1,\"a\":2}";
        createVm.CharCountLabel.Should().Contain("13");
        createVm.FormatSqlOrJsonCommand.Execute(null);
        createVm.ContentText.Should().Contain("\n");
        createVm.StatusNote.Should().Contain("格式化");

        createVm.ContentText = "line1\n\n\nline2";
        createVm.RemoveEmptyLinesCommand.Execute(null);
        createVm.ContentText.Should().NotContain("\n\n");

        createVm.ContentText = "hello netclip";
        createVm.ToggleBase64Command.Execute(null);
        var encoded = createVm.ContentText;
        encoded.Should().NotBe("hello netclip");
        createVm.ToggleBase64Command.Execute(null);
        createVm.ContentText.Should().Be("hello netclip");

        createVm.ContentText = @"\frac{1}{2}";
        createVm.WrapWithDisplayLatexCommand.Execute(null);
        createVm.ContentText.Should().StartWith("$$").And.EndWith("$$");
        createVm.IsLatexPreviewVisible.Should().BeTrue();
        createVm.HasDetectedLatex.Should().BeTrue();
        createVm.EditorLatexExpression.Should().Contain(@"\frac{1}{2}");
        createVm.EditorLatexIsDisplayMode.Should().BeTrue();

        createVm.ToggleLatexPreviewCommand.Execute(null);
        createVm.IsLatexPreviewVisible.Should().BeFalse();

        // Inline group creation
        createVm.ToggleAddGroupCommand.Execute(null);
        createVm.IsAddingGroup.Should().BeTrue();
        createVm.NewGroupName = "   ";
        await createVm.CreateGroupInlineCommand.ExecuteAsync(null);
        createVm.AvailableGroups.Should().HaveCount(2);

        createVm.NewGroupName = "数学公式";
        await createVm.CreateGroupInlineCommand.ExecuteAsync(null);
        createVm.AvailableGroups.Should().HaveCount(3);
        createVm.SelectedGroup!.Name.Should().Be("数学公式");
        createVm.IsAddingGroup.Should().BeFalse();

        ClipboardEntry? createdEntry = null;
        createVm.Completed += (_, e) => createdEntry = e;
        createVm.AliasText = "二分之一";
        createVm.IsPinned = true;
        createVm.NeverAutoDelete = true;
        createVm.QuickKeyGesture = "Ctrl+Alt+9";
        await createVm.SaveChangesCommand.ExecuteAsync(null);

        createdEntry.Should().NotBeNull();
        createdEntry!.Alias.Should().Be("二分之一");
        createdEntry.IsPinned.Should().BeTrue();
        createdEntry.NeverAutoDelete.Should().BeTrue();

        // 2. Edit existing LaTeX entry auto-enables LaTeX preview + SaveAsNewClip creates copy
        var editVm = new ClipEditorViewModel(ws.HistoryService, [initialGroup], createdEntry);
        editVm.IsCreateMode.Should().BeFalse();
        editVm.DialogTitle.Should().Contain("编辑");
        editVm.IsLatexPreviewVisible.Should().BeTrue();

        editVm.ContentText = "   ";
        await editVm.SaveAsNewClipCommand.ExecuteAsync(null);
        editVm.StatusNote.Should().Contain("不能为空");

        ClipboardEntry? copySaved = null;
        editVm.Completed += (_, e) => copySaved = e;
        editVm.ContentText = @"$$E = mc^2$$";
        await editVm.SaveAsNewClipCommand.ExecuteAsync(null);
        copySaved.Should().NotBeNull();
        copySaved!.Alias.Should().Be("二分之一 (副本)");

        // 3. Edit existing entry updates properties cleanly
        ClipboardEntry? updatedEntry = null;
        var editVm2 = new ClipEditorViewModel(ws.HistoryService, [initialGroup], createdEntry);
        editVm2.Completed += (_, e) => updatedEntry = e;
        editVm2.AliasText = "更新后的别名";
        await editVm2.SaveChangesCommand.ExecuteAsync(null);
        updatedEntry.Should().NotBeNull();
        updatedEntry!.Alias.Should().Be("更新后的别名");

        // 4. Readonly Image entry sets status note and passes null text on save
        var imgEntry = ClipboardEntryBuilder.Image("demo.png", 100, 80, 1024).WithId(99).Build();
        var mockHistory = Substitute.For<IClipboardHistoryService>();
        mockHistory.CurrentSettings.Returns(new AppSettings());
        mockHistory.UpdateEntryPropertiesAsync(
                99, Arg.Is<string?>(s => s == null), Arg.Any<string?>(), Arg.Any<long?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<ClipboardEntry?>(imgEntry));

        var imgVm = new ClipEditorViewModel(mockHistory, [], imgEntry);
        imgVm.IsTextEditable.Should().BeFalse();
        imgVm.StatusNote.Should().Contain("只读预览");
        await imgVm.SaveChangesCommand.ExecuteAsync(null);
        await mockHistory.Received(1).UpdateEntryPropertiesAsync(
            99, Arg.Is<string?>(s => s == null), Arg.Any<string?>(), Arg.Any<long?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

        // 5. Save exception is caught and surfaced into StatusNote; Cancel fires event
        mockHistory.UpdateEntryPropertiesAsync(
                99, Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<long?>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("热键冲突"));

        await imgVm.SaveChangesCommand.ExecuteAsync(null);
        imgVm.StatusNote.Should().Be("热键冲突");

        var cancelled = false;
        imgVm.Cancelled += (_, _) => cancelled = true;
        imgVm.CancelCommand.Execute(null);
        cancelled.Should().BeTrue();
    }

    [Fact]
    public async Task AboutViewModel_HandlesNullService_UpToDate_ExceptionRecovery_InvalidUrl_AndClose()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("AboutVm");

        // 1. Null update service does not throw
        var noSvcVm = new AboutViewModel(updateCheckService: null, storagePaths: ws.StoragePaths);
        noSvcVm.HasStoragePaths.Should().BeTrue();
        noSvcVm.DataDirectoryPath.Should().Be(ws.TempDirectory);
        noSvcVm.LogsDirectoryPath.Should().Be(ws.LogsDirectory);
        noSvcVm.RuntimeSummary.Should().StartWith("v")
            .And.NotContain("Avalonia")
            .And.NotContain(".NET")
            .And.NotContain("SQLite");
        await noSvcVm.CheckForUpdatesCommand.ExecuteAsync(null);
        noSvcVm.IsCheckingUpdates.Should().BeFalse();

        // 2. Up-to-date result clears LatestReleaseUrl
        var upToDateSvc = SubstituteFactory.CreateUpdateCheckService("1.0.0", hasUpdate: false);
        var vm = new AboutViewModel(upToDateSvc, ws.StoragePaths);
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        vm.HasLatestReleaseUrl.Should().BeFalse();
        vm.UpdateStatusText.Should().Contain("最新");

        // 3. Throwing update service resets IsCheckingUpdates and populates error status
        var failingSvc = Substitute.For<IUpdateCheckService>();
        failingSvc.CurrentVersion.Returns("1.0.0");
        failingSvc.CheckForUpdatesAsync(Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("offline"));

        var failVm = new AboutViewModel(failingSvc, ws.StoragePaths);
        await failVm.CheckForUpdatesCommand.ExecuteAsync(null);
        failVm.IsCheckingUpdates.Should().BeFalse();
        failVm.HasLatestReleaseUrl.Should().BeFalse();
        failVm.UpdateStatusText.Should().NotBeNullOrWhiteSpace().And.NotContain("offline");

        // 4. OpenLatestRelease with invalid scheme captures error without launching process
        failVm.LatestReleaseUrl = "javascript:alert(1)";
        failVm.OpenLatestReleaseCommand.Execute(null);
        failVm.UpdateStatusText.Should().NotBeNullOrWhiteSpace();

        // 5. OpenDataDirectory / OpenLogsDirectory with missing folder reports safe error
        var missingPaths = ws.StoragePaths with
        {
            DataDirectory = Path.Combine(ws.TempDirectory, "non_existent_dir_1"),
            LogsDirectory = Path.Combine(ws.TempDirectory, "non_existent_dir_2")
        };
        var missingVm = new AboutViewModel(upToDateSvc, missingPaths);
        missingVm.OpenDataDirectoryCommand.Execute(null);
        missingVm.UpdateStatusText.Should().NotBeNullOrWhiteSpace();
        missingVm.OpenLogsDirectoryCommand.Execute(null);

        // 6. Close fires RequestClose
        var closed = false;
        vm.RequestClose += (_, _) => closed = true;
        vm.CloseCommand.Execute(null);
        closed.Should().BeTrue();
    }

    [Fact]
    public async Task OnboardingViewModel_HidesRawExceptionMessages_OnUpdateCheckAndDittoImportFailure()
    {
        await using var ws = await NetClipWorkspaceFixture.CreateAsync("OnboardingErr");
        var lanSync = SubstituteFactory.CreateLanSyncService();
        var failingUpdate = Substitute.For<IUpdateCheckService>();
        failingUpdate.CurrentVersion.Returns("1.2.0");
        failingUpdate.CheckForUpdatesAsync(Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("RAW_NETWORK_SOCKET_10060"));

        var failingTransfer = Substitute.For<IDataTransferService>();
        failingTransfer.ImportDittoDatabaseAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new IOException("RAW_SQLITE_FILE_LOCK_ERROR"));

        using var vm = new OnboardingViewModel(ws.HistoryService, ws.StartupService, lanSync, failingTransfer, failingUpdate);
        vm.CurrentVersionLabel.Should().Be("v1.2.0");

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        vm.IsCheckingUpdates.Should().BeFalse();
        vm.HasLatestReleaseUrl.Should().BeFalse();
        vm.UpdateStatusText.Should().NotBeNullOrWhiteSpace().And.NotContain("RAW_NETWORK_SOCKET_10060");

        await vm.ImportDittoDatabaseAsync(Path.Combine(ws.TempDirectory, "Ditto.db"));
        vm.ImportStatusText.Should().NotBeNullOrWhiteSpace().And.NotContain("RAW_SQLITE_FILE_LOCK_ERROR");
    }

    [Fact]
    public void DiscoveredPeerItemViewModel_ExposesModelFieldsAndSelectionLabel()
    {
        var model = new DiscoveredLanPeer("MAC-MINI", "192.168.1.99", 23443, "Windows 11", "1.0.0", 6);
        var item = new DiscoveredPeerItemViewModel(model);

        item.DeviceName.Should().Be("MAC-MINI");
        item.Host.Should().Be("192.168.1.99");
        item.Port.Should().Be(23443);
        item.OsVersion.Should().Be("Windows 11");
        item.AppVersion.Should().Be("1.0.0");
        item.LatencyMs.Should().Be(6);
        item.SelectButtonLabel.Should().Be("选择");

        item.IsSelected = true;
        item.SelectButtonLabel.Should().Be("已选中");
    }
}
