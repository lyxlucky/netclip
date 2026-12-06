using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Logging;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;

namespace NetClip.App;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private WindowIcon? _appIcon;
    private NetClipLoggingRuntime? _ownedLoggingRuntime;
    private ILoggingControlService? _loggingControl;
    private ILogger<App>? _logger;
    private IClipboardHistoryService? _historyService;
    private IClipboardGateway? _clipboardGateway;
    private IClipboardMonitor? _clipboardMonitor;
    private IGlobalHotkeyService? _hotkeyService;
    private IForegroundWindowService? _foregroundWindowService;
    private IDataTransferService? _dataTransferService;
    private IStartupRegistrationService? _startupService;
    private ILanSyncService? _lanSyncService;
    private IUpdateCheckService? _updateCheckService;
    private IAppUpdateService? _appUpdateService;
    private ILatexRenderService? _latexRenderService;
    private AsyncLatexRenderCache? _latexRenderCache;
    private IUrlPreviewService? _urlPreviewService;
    private IOcrManagerService? _ocrManagerService;
    private IOcrService _ocrService = PluggablePlaceholderOcrService.Instance;
    private PasteExecutionCoordinator? _pasteCoordinator;
    private GlobalHotkeyOrchestrator? _hotkeyOrchestrator;

    private MainWindow? _mainWindow;
    private QuickPasteWindow? _quickPasteWindow;
    private TrayPopoverWindow? _trayPopoverWindow;
    private SettingsWindow? _settingsWindow;
    private AboutDialog? _aboutDialog;
    private MainWindowViewModel? _mainViewModel;
    private MainWindowViewModel? _quickPasteViewModel;
    private TrayPopoverViewModel? _trayPopoverViewModel;
    private TrayIconVisualState? _lastAppliedTrayIconState;
    private bool? _lastAppliedTrayIconDark;
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _openQuickMenuItem;
    private NativeMenuItem? _openWorkbenchMenuItem;
    private NativeMenuItem? _plainTextLatestMenuItem;
    private NativeMenuItem? _broadcastLanMenuItem;
    private NativeMenuItem? _openPopoverMenuItem;
    private NativeMenuItem? _togglePauseMenuItem;
    private NativeMenuItem? _pause15MinMenuItem;
    private NativeMenuItem? _settingsMenuItem;
    private NativeMenuItem? _aboutMenuItem;
    private NativeMenuItem? _exitMenuItem;
    private UpdateCheckResult? _lastUpdateCheckResult;
    private ResolvedStoragePaths? _storagePaths;

    private readonly CancellationTokenSource _shutdownCts = new();
    private int _restartInitiated;
    private int _shutdownCleanupCompleted;
    private bool _lanEventsAttached;

    public static SingleInstanceGuard? InstanceGuard { get; set; }
    public static NetClipLoggingRuntime? LoggingRuntime { get; set; }
    public static ResolvedStoragePaths? ResolvedStoragePaths { get; set; }
    public static bool StartMinimizedRequested { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.ShutdownRequested += OnShutdownRequested;
            InitializeServices(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void InitializeServices(IClassicDesktopStyleApplicationLifetime desktop)
    {
        _desktop = desktop;
        _storagePaths = ResolvedStoragePaths ?? StoragePathResolver.Resolve();
        Directory.CreateDirectory(_storagePaths.DataDirectory);

        var activeLoggingRuntime = LoggingRuntime;
        if (activeLoggingRuntime is null)
        {
            _ownedLoggingRuntime = NetClipLoggingHost.Initialize(_storagePaths);
            activeLoggingRuntime = _ownedLoggingRuntime;
        }

        _serviceProvider = AppCompositionRoot.BuildServiceProvider(_storagePaths, activeLoggingRuntime);
        AppLoggerHub.Configure(_serviceProvider.GetRequiredService<ILoggerFactory>());

        _loggingControl = _serviceProvider.GetRequiredService<ILoggingControlService>();
        _logger = _serviceProvider.GetRequiredService<ILogger<App>>();
        _historyService = _serviceProvider.GetRequiredService<IClipboardHistoryService>();
        _clipboardGateway = _serviceProvider.GetRequiredService<IClipboardGateway>();
        _clipboardMonitor = _serviceProvider.GetRequiredService<IClipboardMonitor>();
        _hotkeyService = _serviceProvider.GetRequiredService<IGlobalHotkeyService>();
        _foregroundWindowService = _serviceProvider.GetRequiredService<IForegroundWindowService>();
        _dataTransferService = _serviceProvider.GetRequiredService<IDataTransferService>();
        _startupService = _serviceProvider.GetRequiredService<IStartupRegistrationService>();
        _lanSyncService = _serviceProvider.GetRequiredService<ILanSyncService>();
        _appUpdateService = _serviceProvider.GetRequiredService<IAppUpdateService>();
        _updateCheckService = _serviceProvider.GetRequiredService<IUpdateCheckService>();
        _appUpdateService.UpdateCheckCompleted += OnUpdateCheckCompletedForTrayMenu;
        _latexRenderService = _serviceProvider.GetRequiredService<ILatexRenderService>();
        _latexRenderCache = _serviceProvider.GetRequiredService<AsyncLatexRenderCache>();
        _urlPreviewService = _serviceProvider.GetRequiredService<IUrlPreviewService>();
        AsyncLatexRenderCache.ConfigureShared(_latexRenderCache);
        _ocrManagerService = _serviceProvider.GetRequiredService<IOcrManagerService>();
        _ocrService = _ocrManagerService;
        _pasteCoordinator = _serviceProvider.GetRequiredService<PasteExecutionCoordinator>();
        _pasteCoordinator.BlockedByElevation += OnPasteBlockedByElevation;
        _hotkeyOrchestrator = _serviceProvider.GetRequiredService<GlobalHotkeyOrchestrator>();

        Dispatcher.UIThread.UnhandledException += OnUiThreadUnhandledException;

        // Keep startup lightweight: only build the pure-C# TrayPopoverViewModel eagerly for native TrayIcon state,
        // and lazily materialize MainWindow / QuickPasteWindow / TrayPopoverWindow (plus heavy ViewModels) on first use.
        _trayPopoverViewModel = new TrayPopoverViewModel(
            _historyService,
            _serviceProvider.GetRequiredService<IImageStorageService>(),
            _lanSyncService,
            _updateCheckService,
            uiPost: action => Dispatcher.UIThread.Post(action));

        _appIcon = AppIconFactory.CreateWindowIcon();
        ActualThemeVariantChanged += OnApplicationThemeVariantChanged;
        ThemeAppearanceService.NativeRoundedShadowHook = hwnd => _foregroundWindowService?.TryEnableRoundedGlassWindow(hwnd);
        WireTrayViewModelEvents(desktop, _trayPopoverViewModel);

        if (_clipboardGateway is AvaloniaClipboardGateway avaloniaGateway)
        {
            avaloniaGateway.AttachTopLevelProvider(() =>
            {
                if (_mainWindow?.Clipboard is not null) return _mainWindow;
                if (_quickPasteWindow?.Clipboard is not null) return _quickPasteWindow;
                foreach (var win in desktop.Windows)
                {
                    if (win.Clipboard is not null) return win;
                }

                return EnsureMainWindow();
            });
        }

        _historyService.SettingsChanged += (_, settings) =>
        {
            Dispatcher.UIThread.Post(() => ApplySettings(settings));
            _ = SyncAllGlobalHotkeysAsync();
        };
        _historyService.HistoryChanged += (_, _) => _ = SyncPerClipHotkeysAsync();
        Loc.LanguageChanged += OnGlobalLanguageChanged;

        SetupTrayIcon(desktop, _appIcon);

        if (InstanceGuard is not null)
        {
            InstanceGuard.ActivationRequested += (_, _) =>
                Dispatcher.UIThread.Post(() => EnsureMainWindow()?.ShowWorkbench());
        }

        _ = BootstrapAsync();
    }

    private MainWindowViewModel? EnsureMainViewModel()
    {
        if (_mainViewModel is not null)
        {
            return _mainViewModel;
        }

        if (_historyService is null || _serviceProvider is null || _hotkeyService is null ||
            _startupService is null || _storagePaths is null || _desktop is null || _lanSyncService is null)
        {
            return null;
        }

        var vm = new MainWindowViewModel(
            _historyService,
            _serviceProvider.GetRequiredService<IImageStorageService>(),
            _hotkeyService,
            _startupService,
            _storagePaths.DataDirectory,
            uiPost: action => Dispatcher.UIThread.Post(action),
            dataTransferService: _dataTransferService,
            storagePaths: _storagePaths)
        {
            IsFluentWindowMode = true
        };
        vm.AttachFluentServices(_lanSyncService, _ocrService, _updateCheckService, _latexRenderService, _latexRenderCache, _urlPreviewService);
        WireViewModelEvents(_desktop, vm);

        _hotkeyOrchestrator?.ReplayCachedStatus(vm.ReportHotkeyRegistrationStatus, vm.ReportHotkeyDisabled);

        _mainViewModel = vm;
        return vm;
    }

    private MainWindow? EnsureMainWindow()
    {
        if (_mainWindow is not null)
        {
            return _mainWindow;
        }

        var vm = EnsureMainViewModel();
        if (vm is null || _foregroundWindowService is null || _dataTransferService is null)
        {
            return null;
        }

        _mainWindow = new MainWindow(vm, _foregroundWindowService, _dataTransferService)
        {
            Icon = _appIcon ?? AppIconFactory.CreateWindowIcon()
        };
        ThemeAppearanceService.RegisterWindow(_mainWindow, _historyService?.CurrentSettings);
        return _mainWindow;
    }

    private MainWindowViewModel? EnsureQuickPasteViewModel()
    {
        if (_quickPasteViewModel is not null)
        {
            return _quickPasteViewModel;
        }

        if (_historyService is null || _serviceProvider is null || _hotkeyService is null ||
            _startupService is null || _storagePaths is null || _desktop is null || _lanSyncService is null)
        {
            return null;
        }

        // Dedicated QuickPaste ViewModel so Workbench & QuickPaste filters/search/selection never contaminate each other
        var vm = new MainWindowViewModel(
            _historyService,
            _serviceProvider.GetRequiredService<IImageStorageService>(),
            _hotkeyService,
            _startupService,
            _storagePaths.DataDirectory,
            uiPost: action => Dispatcher.UIThread.Post(action),
            dataTransferService: _dataTransferService,
            storagePaths: _storagePaths)
        {
            IsFluentWindowMode = true
        };
        vm.AttachFluentServices(_lanSyncService, _ocrService, _updateCheckService, _latexRenderService, _latexRenderCache, _urlPreviewService);
        WireViewModelEvents(_desktop, vm);
        _quickPasteViewModel = vm;
        return vm;
    }

    private QuickPasteWindow? EnsureQuickPasteWindow()
    {
        if (_quickPasteWindow is not null)
        {
            return _quickPasteWindow;
        }

        var vm = EnsureQuickPasteViewModel();
        if (vm is null || _foregroundWindowService is null || _historyService is null)
        {
            return null;
        }

        _quickPasteWindow = new QuickPasteWindow(vm, _foregroundWindowService, _historyService)
        {
            Icon = _appIcon ?? AppIconFactory.CreateWindowIcon()
        };
        ThemeAppearanceService.RegisterWindow(_quickPasteWindow, _historyService.CurrentSettings);
        return _quickPasteWindow;
    }

    private TrayPopoverWindow? EnsureTrayPopoverWindow()
    {
        if (_trayPopoverWindow is not null)
        {
            return _trayPopoverWindow;
        }

        if (_trayPopoverViewModel is null || _foregroundWindowService is null)
        {
            return null;
        }

        _trayPopoverWindow = new TrayPopoverWindow(_trayPopoverViewModel, _foregroundWindowService)
        {
            Icon = _appIcon ?? AppIconFactory.CreateWindowIcon()
        };
        ThemeAppearanceService.RegisterWindow(
            _trayPopoverWindow,
            _historyService?.CurrentSettings,
            enableNativeRoundedShadow: false,
            allowBackdropMaterial: false);
        return _trayPopoverWindow;
    }

    private void WireViewModelEvents(IClassicDesktopStyleApplicationLifetime desktop, MainWindowViewModel vm)
    {
        vm.RequestExitApplication += (_, _) => desktop.Shutdown();

        vm.OpenWorkbenchWindowRequested += (_, _) =>
        {
            _quickPasteWindow?.Hide();
            EnsureMainWindow()?.ShowWorkbench();
        };

        vm.OpenQuickPasteWindowRequested += (_, _) => ShowQuickPasteUsingLastExternalWindow();

        vm.OpenSettingsWindowRequested += (_, tabKey) => ShowSettingsWindow(tabKey ?? "general");
        vm.OpenClipEditorRequested += (_, entry) => _ = RunUiTaskSafelyAsync(() => ShowClipEditorAsync(entry), Loc.T(LKeys.App_Ctx_OpenClipEditor));
        vm.OpenLightboxRequested += (_, entryVm) => _ = RunUiTaskSafelyAsync(() => ShowLightboxAsync(entryVm), Loc.T(LKeys.App_Ctx_OpenLightbox));
        vm.OpenLanPairingRequested += (_, _) => _ = RunUiTaskSafelyAsync(() => ShowLanPairingDialogAsync(GetBestActiveOwner()), Loc.T(LKeys.App_Ctx_OpenLanPairing));
        vm.OpenOnboardingRequested += (_, _) => _ = RunUiTaskSafelyAsync(() => ShowOnboardingWindowAsync(isManualOpen: true), Loc.T(LKeys.App_Ctx_OpenOnboarding));
        vm.OpenAboutRequested += (_, _) => ShowAboutDialog();

        vm.HideAndPasteRequested += (_, e) => _ = RunUiTaskSafelyAsync(() => ExecuteHideAndPasteAsync(e, vm.NotifyStatus), Loc.T(LKeys.App_Ctx_AutoPaste));
    }

    private void WireTrayViewModelEvents(IClassicDesktopStyleApplicationLifetime desktop, TrayPopoverViewModel trayVm)
    {
        trayVm.RequestExitApplication += (_, _) => desktop.Shutdown();
        trayVm.OpenWorkbenchWindowRequested += (_, _) =>
        {
            _quickPasteWindow?.Hide();
            var prevHwnd = _foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero;
            EnsureMainWindow()?.ShowWorkbench(prevHwnd);
        };
        trayVm.OpenQuickPasteWindowRequested += (_, _) => ShowQuickPasteUsingLastExternalWindow();
        trayVm.OpenSettingsWindowRequested += (_, tabKey) => ShowSettingsWindow(tabKey ?? "general");
        trayVm.OpenAboutRequested += (_, _) => ShowAboutDialog();
        trayVm.HideAndPasteRequested += (_, e) => _ = RunUiTaskSafelyAsync(
            () => ExecuteHideAndPasteAsync(e, msg => _mainViewModel?.NotifyStatus(msg)),
            Loc.T(LKeys.App_Ctx_TrayAutoPaste));
        trayVm.TrayVisualStateChanged += (_, _) => Dispatcher.UIThread.Post(SyncTrayIconAppearance);
    }

    private Task ExecuteHideAndPasteAsync(PasteActionRequestedEventArgs e, Action<string> notifyStatus)
    {
        var context = new PasteTargetContext(
            IsQuickPasteVisible: _quickPasteWindow?.IsVisible == true,
            QuickPasteCapturedHwnd: _quickPasteWindow?.CapturedTargetWindowHandle ?? nint.Zero,
            IsQuickPasteAlwaysOpenLocked: _quickPasteViewModel?.IsAlwaysOpenLocked ?? false,
            IsMainWindowVisible: _mainWindow?.IsVisible == true,
            MainWindowCapturedHwnd: _mainWindow?.CapturedTargetWindowHandle ?? nint.Zero);

        return AppSessionOrchestrator.ExecuteHideAndPasteAsync(
            e,
            context,
            _historyService,
            _foregroundWindowService,
            _pasteCoordinator,
            hideQuickPaste: () => _quickPasteWindow?.Hide(),
            hideMainWindow: () => _mainWindow?.Hide(),
            notifyStatus: notifyStatus,
            ct: _shutdownCts.Token);
    }

    private Window? GetBestActiveOwner()
    {
        if (_settingsWindow is { IsVisible: true, WindowState: not WindowState.Minimized }) return _settingsWindow;
        if (_quickPasteWindow is { IsVisible: true, WindowState: not WindowState.Minimized }) return _quickPasteWindow;
        if (_mainWindow is { IsVisible: true, WindowState: not WindowState.Minimized }) return _mainWindow;
        return null;
    }

    private void ShowSettingsWindow(string tabKey)
    {
        if (_historyService is null || _lanSyncService is null || _dataTransferService is null ||
            _startupService is null || _storagePaths is null)
        {
            return;
        }

        var (resolvedTab, resolvedAnchor) = SettingsWindow.ParseNavigationTarget(tabKey);

        if (_settingsWindow is not null)
        {
            if (_settingsWindow.DataContext is SettingsViewModel existingVm)
            {
                existingVm.RequestNavigateToTabAndAnchor(resolvedTab, resolvedAnchor);
            }

            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }

            WindowPlacementHelper.EnsureWindowOnScreen(_settingsWindow, _foregroundWindowService);

            if (_settingsWindow.IsVisible && !FlickerFreeWindowPresenter.IsCloakRevealPending(_settingsWindow))
            {
                _settingsWindow.Activate();
                var settingsHandle = _settingsWindow.TryGetPlatformHandle()?.Handle ?? nint.Zero;
                if (settingsHandle != nint.Zero)
                {
                    _foregroundWindowService?.BringWindowToFront(settingsHandle);
                }
            }
            else if (!_settingsWindow.IsVisible)
            {
                FlickerFreeWindowPresenter.Show(_settingsWindow, _foregroundWindowService);
            }

            return;
        }

        var hotkeySnapshot = _hotkeyOrchestrator?.GetSnapshot() ?? new GlobalHotkeySyncSnapshot(false, false, false, false);
        var activeConflictCount = _hotkeyOrchestrator?.GetActiveConflictCount() ?? 0;

        var vm = new SettingsViewModel(
            _historyService,
            _lanSyncService,
            _dataTransferService,
            _startupService,
            _storagePaths,
            _hotkeyService,
            activeConflictCount,
            _loggingControl,
            hotkeySnapshot.PrimaryConflict,
            hotkeySnapshot.WorkbenchConflict,
            hotkeySnapshot.PlainTextConflict,
            hotkeySnapshot.PauseCaptureConflict,
            _urlPreviewService,
            syncGlobalHotkeysAsync: () => SyncAllGlobalHotkeysAsync(),
            ocrManagerService: _ocrManagerService);
        vm.SelectTabCommand.Execute(resolvedTab);
        vm.RequestOpenLanPairing += (_, _) => _ = RunUiTaskSafelyAsync(async () =>
        {
            var draft = vm.GetLanPairingDefaults();
            await ShowLanPairingDialogAsync(_settingsWindow, peerToEdit: null, draftSharedKey: draft.SharedKey, draftPort: draft.Port);
            await vm.RefreshDynamicMetricsAsync();
        }, Loc.T(LKeys.App_Ctx_LanPairing));
        vm.RequestEditLanPeer += (_, peer) => _ = RunUiTaskSafelyAsync(async () =>
        {
            var draft = vm.GetLanPairingDefaults();
            await ShowLanPairingDialogAsync(_settingsWindow, peerToEdit: peer, draftSharedKey: draft.SharedKey, draftPort: draft.Port);
            await vm.RefreshDynamicMetricsAsync();
        }, Loc.T(LKeys.App_Ctx_EditLanPeer));
        vm.RequestRestartApplication += (_, _) => RestartApplication();
        vm.RequestOpenAbout += (_, _) => ShowAboutDialog();
        vm.StatusFeedback += (_, msg) => _mainViewModel?.NotifyStatus(msg);

        var referenceWindow = GetBestActiveOwner();
        _settingsWindow = new SettingsWindow(vm, resolvedAnchor);
        ThemeAppearanceService.RegisterWindow(_settingsWindow, _historyService.CurrentSettings);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        WindowPlacementHelper.PrepareCenteredOnScreen(_settingsWindow, referenceWindow, _foregroundWindowService);
        FlickerFreeWindowPresenter.Show(_settingsWindow, _foregroundWindowService);
    }

    private async Task ShowClipEditorAsync(ClipboardEntry? entryToEdit)
    {
        if (_historyService is null) return;
        var groups = await _historyService.GetGroupsAsync();
        var vm = new ClipEditorViewModel(_historyService, groups, entryToEdit, _latexRenderCache);
        var dialog = new ClipEditorDialog(vm);
        ThemeAppearanceService.RegisterWindow(dialog, _historyService.CurrentSettings);

        var owner = GetBestActiveOwner();
        WindowPlacementHelper.PrepareCenteredOnOwnerOrScreen(dialog, owner, _foregroundWindowService);
        if (owner is not null)
        {
            await FlickerFreeWindowPresenter.ShowDialogAsync<ClipboardEntry?>(dialog, owner, _foregroundWindowService);
        }
        else
        {
            FlickerFreeWindowPresenter.Show(dialog, _foregroundWindowService);
        }
    }

    private async Task ShowLightboxAsync(ClipboardEntryViewModel entryVm)
    {
        if (_historyService is null) return;
        var vm = new LightboxViewModel(entryVm, _ocrService, _historyService);
        vm.RequestPasteImage += (_, entry) =>
        {
            var activeVm = _quickPasteWindow?.IsVisible == true ? _quickPasteViewModel : (_mainViewModel ?? EnsureMainViewModel());
            if (activeVm is not null)
            {
                activeVm.SelectedEntry = entry;
                activeVm.PasteSelectedCommand.Execute(null);
            }
        };
        vm.RequestSaveAsPng += (_, entry) =>
        {
            var activeVm = _quickPasteWindow?.IsVisible == true ? _quickPasteViewModel : (_mainViewModel ?? EnsureMainViewModel());
            activeVm?.RequestSaveImageAsCommand.Execute(entry);
        };
        vm.RequestOpenOcrSettings += (_, _) => ShowSettingsWindow("ocr:card_ocr_provider");

        var lightbox = new QuickPasteLightboxWindow(vm);
        ThemeAppearanceService.RegisterWindow(lightbox, _historyService.CurrentSettings);
        var owner = GetBestActiveOwner();
        WindowPlacementHelper.PrepareCenteredOnOwnerOrScreen(lightbox, owner, _foregroundWindowService);
        if (owner is not null)
        {
            await FlickerFreeWindowPresenter.ShowDialogAsync(lightbox, owner, _foregroundWindowService);
        }
        else
        {
            FlickerFreeWindowPresenter.Show(lightbox, _foregroundWindowService);
        }
    }

    private async Task ShowLanPairingDialogAsync(
        Window? owner,
        LanPeer? peerToEdit = null,
        string? draftSharedKey = null,
        int? draftPort = null)
    {
        if (_lanSyncService is null || _historyService is null) return;
        var s = _historyService.CurrentSettings;
        var effectiveKey = !string.IsNullOrWhiteSpace(draftSharedKey) ? draftSharedKey : s.LanSyncSharedKey;
        var effectivePort = draftPort is >= 1024 and <= 65534 ? draftPort.Value : s.LanSyncPort;
        var vm = new LanPeerPairingViewModel(_lanSyncService, effectiveKey, effectivePort, peerToEdit);
        var dialog = new LanPeerPairingDialog(vm);
        ThemeAppearanceService.RegisterWindow(dialog, s);
        WindowPlacementHelper.PrepareCenteredOnOwnerOrScreen(dialog, owner, _foregroundWindowService);

        if (owner is not null)
        {
            await FlickerFreeWindowPresenter.ShowDialogAsync<LanPeer?>(dialog, owner, _foregroundWindowService);
        }
        else
        {
            FlickerFreeWindowPresenter.Show(dialog, _foregroundWindowService);
        }

        if (_mainViewModel is not null)
        {
            await _mainViewModel.RefreshLanPeersAsync();
        }
    }

    private void ShowAboutDialog()
    {
        if (_aboutDialog is not null)
        {
            if (_aboutDialog.WindowState == WindowState.Minimized)
            {
                _aboutDialog.WindowState = WindowState.Normal;
            }

            WindowPlacementHelper.EnsureWindowOnScreen(_aboutDialog, _foregroundWindowService);

            if (_aboutDialog.IsVisible && !FlickerFreeWindowPresenter.IsCloakRevealPending(_aboutDialog))
            {
                _aboutDialog.Activate();
                var aboutHandle = _aboutDialog.TryGetPlatformHandle()?.Handle ?? nint.Zero;
                if (aboutHandle != nint.Zero)
                {
                    _foregroundWindowService?.BringWindowToFront(aboutHandle);
                }
            }
            return;
        }

        var referenceWindow = GetBestActiveOwner();
        var vm = new AboutViewModel(_updateCheckService, _storagePaths, TryLaunchDownloadedUpdateInstaller);
        _aboutDialog = new AboutDialog(vm);
        if (_historyService is not null)
        {
            ThemeAppearanceService.RegisterWindow(_aboutDialog, _historyService.CurrentSettings);
        }

        _aboutDialog.Closed += (_, _) => _aboutDialog = null;
        WindowPlacementHelper.PrepareCenteredOnScreen(_aboutDialog, referenceWindow, _foregroundWindowService);
        FlickerFreeWindowPresenter.Show(_aboutDialog, _foregroundWindowService);
    }

    private async Task ShowOnboardingWindowAsync(bool isManualOpen)
    {
        if (_historyService is null || _startupService is null || _lanSyncService is null || _dataTransferService is null)
        {
            return;
        }

        var referenceWindow = GetBestActiveOwner();
        var vm = new OnboardingViewModel(_historyService, _startupService, _lanSyncService, _dataTransferService, _updateCheckService);
        var win = new OnboardingWindow(vm);
        ThemeAppearanceService.RegisterWindow(win, _historyService.CurrentSettings);

        var tcs = new TaskCompletionSource<bool>();
        win.Closed += (_, _) => tcs.TrySetResult(win.MinimizeToTray);
        WindowPlacementHelper.PrepareCenteredOnScreen(win, referenceWindow, _foregroundWindowService);
        FlickerFreeWindowPresenter.Show(win, _foregroundWindowService);

        var minimizeToTray = await tcs.Task;
        if (!minimizeToTray && !isManualOpen)
        {
            EnsureMainWindow()?.ShowWorkbench();
        }
    }

    private async Task BootstrapAsync()
    {
        if (_historyService is null || _clipboardMonitor is null || _hotkeyService is null || _foregroundWindowService is null)
        {
            return;
        }

        var bootstrapSw = Stopwatch.GetTimestamp();
        try
        {
            if (_loggingControl is not null)
            {
                _loggingControl.LoggingStateChanged += OnLoggingStateChangedForAutoRevert;
            }

            if (_lanSyncService is not null && !_lanEventsAttached)
            {
                _lanSyncService.ClipReceivedFromPeer += OnLanClipReceivedForAutoClipboard;
                _lanSyncService.PeersChanged += OnLanPeersChangedForTrayMenu;
                _lanEventsAttached = true;
            }

            var coreInit = await AppSessionOrchestrator.InitializeCoreRuntimeAsync(
                _historyService,
                _loggingControl,
                _lanSyncService,
                StartMinimizedRequested,
                _shutdownCts.Token);
            var settings = coreInit.Settings;
            var historyInitMs = coreInit.HistoryInitMs;
            var lanStartMs = coreInit.LanStartMs;

            // Attach clipboard monitor & global hotkeys BEFORE showing Onboarding so capture and hotkeys work immediately
            _clipboardMonitor.ClipboardChanged += async (_, _) =>
                await AppSessionOrchestrator.HandleClipboardChangedAsync(
                    _historyService,
                    _lanSyncService,
                    _logger,
                    _shutdownCts.Token);

            _hotkeyService.NamedHotkeyPressed += OnNamedHotkeyPressed;
            var hotkeySw = Stopwatch.GetTimestamp();
            await SyncAllGlobalHotkeysAsync();
            await SyncPerClipHotkeysAsync();
            var hotkeySyncMs = Stopwatch.GetElapsedTime(hotkeySw).TotalMilliseconds;

            _clipboardMonitor.Start();
            _ = AppSessionOrchestrator.RunStartupOrphanImageCleanupAsync(
                _historyService,
                _logger,
                TimeSpan.FromSeconds(4),
                ct: _shutdownCts.Token);
            _ = AppSessionOrchestrator.RunStartupUrlPreviewCacheMaintenanceAsync(
                _urlPreviewService,
                _logger,
                TimeSpan.FromSeconds(15),
                ct: _shutdownCts.Token);
            _ = AppSessionOrchestrator.RunStartupUpdateMaintenanceAndCheckAsync(
                _appUpdateService,
                settings,
                _logger,
                TimeSpan.FromSeconds(6),
                TimeSpan.FromSeconds(6),
                ct: _shutdownCts.Token);

            var shouldShowWorkbenchOnStartup = coreInit.ShouldShowWorkbenchOnStartup;

            if (shouldShowWorkbenchOnStartup)
            {
                var mainVm = await Dispatcher.UIThread.InvokeAsync(EnsureMainViewModel);
                if (mainVm is not null)
                {
                    // Pre-warm SQLite history & LAN peer state BEFORE first Show() so the first rendered frame is already populated
                    mainVm.ScreenMode = AppScreenMode.Workbench;
                    await mainVm.RefreshAsync();
                    await mainVm.RefreshLanPeersAsync();
                }
            }

            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                ApplySettings(settings);
                if (_trayPopoverViewModel is not null)
                {
                    _ = _trayPopoverViewModel.RefreshAsync();
                    _ = _trayPopoverViewModel.RefreshLanPeersAsync();
                }

                if (!settings.HasCompletedOnboarding)
                {
                    await ShowOnboardingWindowAsync(isManualOpen: false);
                }
                else if (StartMinimizedRequested || settings.StartMinimizedToTray)
                {
                    _logger?.StartingMinimizedToTray();
                }
                else
                {
                    EnsureMainWindow()?.ShowWorkbench(skipRefresh: true);
                }
            });

            _logger?.BootstrapCompleted(
                Stopwatch.GetElapsedTime(bootstrapSw).TotalMilliseconds,
                historyInitMs,
                lanStartMs,
                hotkeySyncMs,
                StartMinimizedRequested || settings.StartMinimizedToTray,
                !settings.HasCompletedOnboarding,
                LogCorrelation.FileNameOnly(_storagePaths?.DatabasePath));
        }
        catch (Exception ex)
        {
            _logger?.BootstrapFailed(ex);
        }
    }

    private void OnLanClipReceivedForAutoClipboard(object? sender, ClipboardEntry entry)
    {
        if (_historyService is null || !_historyService.CurrentSettings.LanAutoWriteReceivedToClipboard)
        {
            return;
        }

        _ = Task.Run(() => AppSessionOrchestrator.HandleLanClipReceivedAsync(entry, _historyService, _logger, _shutdownCts.Token));
    }

    private void OnUpdateCheckCompletedForTrayMenu(object? sender, UpdateCheckResult result)
    {
        if (_shutdownCts.IsCancellationRequested)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            _lastUpdateCheckResult = result;
            UpdateAboutTrayMenuHeader();
        });
    }

    private void UpdateAboutTrayMenuHeader()
    {
        if (_aboutMenuItem is null)
        {
            return;
        }

        _aboutMenuItem.Header = AppSessionOrchestrator.BuildAboutMenuHeader(_lastUpdateCheckResult);
    }

    private void OnNamedHotkeyPressed(object? sender, HotkeyPressedEventArgs e)
    {
        if (_hotkeyOrchestrator is null) return;
        var decision = _hotkeyOrchestrator.ResolveNamedHotkeyDispatch(e);

        switch (decision.Kind)
        {
            case HotkeyDispatchKind.QuickPaste:
                Dispatcher.UIThread.Post(() =>
                {
                    _trayPopoverWindow?.Hide();
                    if (_quickPasteWindow?.IsVisible == true)
                    {
                        _quickPasteWindow.Hide();
                    }
                    else
                    {
                        EnsureQuickPasteWindow()?.ShowForQuickPaste(decision.TargetHwnd, decision.TargetProcessName);
                    }
                });
                break;

            case HotkeyDispatchKind.Workbench:
                Dispatcher.UIThread.Post(() =>
                {
                    _trayPopoverWindow?.Hide();
                    _quickPasteWindow?.Hide();
                    if (_mainWindow?.IsVisible == true && _mainWindow.IsActive)
                    {
                        _mainWindow.Hide();
                    }
                    else
                    {
                        EnsureMainWindow()?.ShowWorkbench(decision.TargetHwnd);
                    }
                });
                break;

            case HotkeyDispatchKind.PlainTextPaste:
                _ = _hotkeyOrchestrator.ExecutePlainTextGlobalPasteAsync(decision.TargetHwnd, _shutdownCts.Token);
                break;

            case HotkeyDispatchKind.PauseCapture:
                Dispatcher.UIThread.Post(() => _trayPopoverViewModel?.ToggleMonitoringCaptureCommand.Execute(null));
                break;

            case HotkeyDispatchKind.DirectClip:
                _ = _hotkeyOrchestrator.ExecuteDirectClipHotkeyPasteAsync(decision.ClipId, decision.TargetHwnd, _shutdownCts.Token);
                break;
        }
    }

    private void OnPasteBlockedByElevation(object? sender, PasteBlockedByElevationEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _mainViewModel?.NotifyStatus(e.UserMessage);
            _quickPasteViewModel?.NotifyStatus(e.UserMessage);
        });
    }

    private void OnUiThreadUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger?.UiThreadUnhandledException(e.Exception);
        _mainViewModel?.NotifyStatus(Loc.F(LKeys.App_Status_OperationException, e.Exception.Message));
        e.Handled = true;
    }

    private Task RunUiTaskSafelyAsync(Func<Task> action, string context)
        => AppSessionOrchestrator.RunUiTaskSafelyAsync(
            action,
            context,
            _logger,
            msg => Dispatcher.UIThread.Post(() => _mainViewModel?.NotifyStatus(msg)));

    private Task<GlobalHotkeySyncSnapshot> SyncAllGlobalHotkeysAsync()
    {
        if (_hotkeyOrchestrator is null || _shutdownCts.IsCancellationRequested)
        {
            return Task.FromResult(new GlobalHotkeySyncSnapshot(false, false, false, false));
        }

        return _hotkeyOrchestrator.SyncAllGlobalHotkeysAsync(
            onActionRegistered: (actionId, res) =>
                Dispatcher.UIThread.Post(() => _mainViewModel?.ReportHotkeyRegistrationStatus(actionId, res)),
            onActionDisabled: actionId =>
                Dispatcher.UIThread.Post(() => _mainViewModel?.ReportHotkeyDisabled(actionId)),
            onSnapshotUpdated: snapshot => Dispatcher.UIThread.Post(() =>
            {
                _trayPopoverViewModel?.UpdateHotkeyConflictState(
                    snapshot.PrimaryConflict,
                    snapshot.WorkbenchConflict,
                    snapshot.PlainTextConflict,
                    snapshot.PauseCaptureConflict);
                if (_settingsWindow?.DataContext is SettingsViewModel settingsVm)
                {
                    settingsVm.UpdateHotkeyConflictState(
                        snapshot.PrimaryConflict,
                        snapshot.WorkbenchConflict,
                        snapshot.PlainTextConflict,
                        snapshot.PauseCaptureConflict);
                }
            }),
            ct: _shutdownCts.Token);
    }

    private Task SyncPerClipHotkeysAsync()
    {
        if (_hotkeyOrchestrator is null || _shutdownCts.IsCancellationRequested)
        {
            return Task.CompletedTask;
        }

        return _hotkeyOrchestrator.SyncPerClipHotkeysAsync(_shutdownCts.Token);
    }

    private void ShowQuickPasteUsingLastExternalWindow(nint explicitHwnd = 0)
    {
        var hwnd = explicitHwnd != nint.Zero
            ? explicitHwnd
            : (_foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero);
        var appName = hwnd != nint.Zero
            ? _foregroundWindowService?.GetProcessNameForWindow(hwnd)
            : null;
        EnsureQuickPasteWindow()?.ShowForQuickPaste(hwnd, appName);
    }

    private void HandleTrayLeftClick()
    {
        var decision = AppSessionOrchestrator.ResolveTrayLeftClick(_historyService?.CurrentSettings, _foregroundWindowService);
        switch (decision.Action)
        {
            case TrayLeftClickAction.OpenQuickPaste:
                _trayPopoverWindow?.Hide();
                EnsureQuickPasteWindow()?.ToggleFromTray(decision.TargetHwnd, decision.TargetProcessName);
                break;

            case TrayLeftClickAction.OpenWorkbench:
                _trayPopoverWindow?.Hide();
                _quickPasteWindow?.Hide();
                EnsureMainWindow()?.ToggleFromTray(decision.TargetHwnd);
                break;

            default:
                EnsureTrayPopoverWindow()?.ToggleNearTray();
                break;
        }
    }

    private void OnLanPeersChangedForTrayMenu(object? sender, EventArgs e)
    {
        if (_historyService is null) return;
        Dispatcher.UIThread.Post(() => UpdateTrayLanBroadcastMenuHeader(_historyService.CurrentSettings));
    }

    private void UpdateTrayLanBroadcastMenuHeader(AppSettings settings)
    {
        if (_broadcastLanMenuItem is null)
        {
            return;
        }

        var onlinePeers = _trayPopoverViewModel?.OnlineLanPeerCount ?? _mainViewModel?.OnlineLanPeerCount ?? 0;
        _broadcastLanMenuItem.Header = AppSessionOrchestrator.BuildLanBroadcastMenuHeader(settings, onlinePeers);
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop, WindowIcon icon)
    {
        _openQuickMenuItem = new NativeMenuItem(Loc.F(LKeys.Tray_Menu_OpenQuickPasteWithHotkey, "Ctrl+~"));
        _openQuickMenuItem.Click += (_, _) =>
        {
            _trayPopoverWindow?.Hide();
            ShowQuickPasteUsingLastExternalWindow();
        };

        _openWorkbenchMenuItem = new NativeMenuItem(Loc.F(LKeys.Tray_Menu_OpenWorkbenchWithHotkey, "Ctrl+Alt+V"));
        _openWorkbenchMenuItem.Click += (_, _) =>
        {
            _trayPopoverWindow?.Hide();
            var prevHwnd = _foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero;
            EnsureMainWindow()?.ShowWorkbench(prevHwnd);
        };

        _plainTextLatestMenuItem = new NativeMenuItem(Loc.F(LKeys.Tray_Menu_PlainTextLatestWithHotkey, "Ctrl+Shift+V"));
        _plainTextLatestMenuItem.Click += (_, _) =>
        {
            _trayPopoverWindow?.Hide();
            var targetHwnd = _foregroundWindowService?.GetLastExternalForegroundWindow() ?? nint.Zero;
            if (_trayPopoverViewModel is not null)
            {
                _ = RunUiTaskSafelyAsync(
                    () => _trayPopoverViewModel.ExecuteLatestPlainTextAsync(
                        allowAutoPaste: targetHwnd != nint.Zero,
                        explicitTargetHwnd: targetHwnd != nint.Zero ? targetHwnd : null),
                    Loc.T(LKeys.App_Ctx_PlainTextLatest));
            }
        };

        _broadcastLanMenuItem = new NativeMenuItem(Loc.T(LKeys.Tray_Menu_BroadcastLan));
        _broadcastLanMenuItem.Click += (_, _) =>
        {
            _trayPopoverWindow?.Hide();
            if (_trayPopoverViewModel is not null)
            {
                _ = RunUiTaskSafelyAsync(async () =>
                {
                    var (_, msg) = await _trayPopoverViewModel.BroadcastLatestClipWithResultAsync();
                    _mainViewModel?.NotifyStatus(msg);
                }, Loc.T(LKeys.App_Ctx_BroadcastLatestLan));
            }
        };

        _openPopoverMenuItem = new NativeMenuItem(Loc.T(LKeys.Tray_Menu_OpenPopover));
        _openPopoverMenuItem.Click += (_, _) => EnsureTrayPopoverWindow()?.ToggleNearTray();

        _togglePauseMenuItem = new NativeMenuItem(Loc.T(LKeys.Tray_Menu_PauseCapture));
        _togglePauseMenuItem.Click += (_, _) => _trayPopoverViewModel?.ToggleMonitoringCaptureCommand.Execute(null);

        _pause15MinMenuItem = new NativeMenuItem(Loc.T(LKeys.Tray_Menu_Pause15Min));
        _pause15MinMenuItem.Click += (_, _) => _trayPopoverViewModel?.PauseForMinutesCommand.Execute(15);

        _settingsMenuItem = new NativeMenuItem(Loc.T(LKeys.Tray_Menu_Settings));
        _settingsMenuItem.Click += (_, _) => ShowSettingsWindow("general");

        _aboutMenuItem = new NativeMenuItem(Loc.T(LKeys.Tray_Menu_About));
        _aboutMenuItem.Click += (_, _) => ShowAboutDialog();

        _exitMenuItem = new NativeMenuItem(Loc.T(LKeys.Tray_Menu_Exit));
        _exitMenuItem.Click += (_, _) => desktop.Shutdown();

        var menu = new NativeMenu();
        menu.Items.Add(_openQuickMenuItem);
        menu.Items.Add(_openWorkbenchMenuItem);
        menu.Items.Add(_plainTextLatestMenuItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_broadcastLanMenuItem);
        menu.Items.Add(_openPopoverMenuItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_togglePauseMenuItem);
        menu.Items.Add(_pause15MinMenuItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_settingsMenuItem);
        menu.Items.Add(_aboutMenuItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_exitMenuItem);

        _trayIcon = new TrayIcon
        {
            Icon = icon,
            ToolTipText = Loc.T(LKeys.Tray_DefaultToolTip),
            Menu = menu,
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => HandleTrayLeftClick();

        TrayIcon.SetIcons(this, new TrayIcons { _trayIcon });
    }

    private void OnGlobalLanguageChanged(object? sender, AppLanguage _)
    {
        if (_shutdownCts.IsCancellationRequested)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            var settings = _historyService?.CurrentSettings ?? new AppSettings();
            RefreshTrayMenuLocalization(settings);
        });
    }

    private void RefreshTrayMenuLocalization(AppSettings settings)
    {
        var onlinePeers = _trayPopoverViewModel?.OnlineLanPeerCount ?? _mainViewModel?.OnlineLanPeerCount ?? 0;
        var headers = AppSessionOrchestrator.BuildTrayMenuHeaders(
            settings,
            _historyService?.CapturePausedUntilUtc,
            onlinePeers,
            _lastUpdateCheckResult,
            DateTimeOffset.UtcNow);

        if (_openQuickMenuItem is not null) _openQuickMenuItem.Header = headers.OpenQuickPasteHeader;
        if (_openWorkbenchMenuItem is not null) _openWorkbenchMenuItem.Header = headers.OpenWorkbenchHeader;
        if (_plainTextLatestMenuItem is not null) _plainTextLatestMenuItem.Header = headers.PlainTextLatestHeader;
        if (_broadcastLanMenuItem is not null) _broadcastLanMenuItem.Header = headers.BroadcastLanHeader;
        if (_openPopoverMenuItem is not null) _openPopoverMenuItem.Header = headers.OpenPopoverHeader;
        if (_togglePauseMenuItem is not null) _togglePauseMenuItem.Header = headers.TogglePauseHeader;
        if (_pause15MinMenuItem is not null) _pause15MinMenuItem.Header = headers.Pause15MinHeader;
        if (_settingsMenuItem is not null) _settingsMenuItem.Header = headers.SettingsHeader;
        if (_aboutMenuItem is not null) _aboutMenuItem.Header = headers.AboutHeader;
        if (_exitMenuItem is not null) _exitMenuItem.Header = headers.ExitHeader;

        if (_trayIcon is not null)
        {
            SyncTrayIconAppearance();
        }
    }

    private void ApplySettings(AppSettings settings)
    {
        Loc.ApplyLanguage(settings.Language);
        _loggingControl?.ApplySettings(
            settings.LogLevel,
            settings.AutoRevertDebugLogAfter30Min,
            settings.EnableStructuredJsonLog);
        ThemeAppearanceService.ApplyAll(settings);
        if (_settingsWindow?.DataContext is SettingsViewModel openSettingsVm)
        {
            openSettingsVm.SyncFromExternalSettingsIfClean(settings);
        }

        RefreshTrayMenuLocalization(settings);
    }

    private void OnApplicationThemeVariantChanged(object? sender, EventArgs e)
    {
        var isDark = AppIconFactory.IsCurrentThemeDark();
        _appIcon = AppIconFactory.CreateWindowIcon(isDark);

        if (_mainWindow is not null) _mainWindow.Icon = _appIcon;
        if (_quickPasteWindow is not null) _quickPasteWindow.Icon = _appIcon;
        if (_trayPopoverWindow is not null) _trayPopoverWindow.Icon = _appIcon;
        if (_settingsWindow is not null) _settingsWindow.Icon = _appIcon;

        SyncTrayIconAppearance();
    }

    private void SyncTrayIconAppearance()
    {
        if (_trayIcon is null || _trayPopoverViewModel is null)
        {
            return;
        }

        var nextState = _trayPopoverViewModel.CurrentIconVisualState;
        var isDark = AppIconFactory.IsCurrentThemeDark();
        if (_lastAppliedTrayIconState != nextState || _lastAppliedTrayIconDark != isDark)
        {
            _lastAppliedTrayIconState = nextState;
            _lastAppliedTrayIconDark = isDark;
            _trayIcon.Icon = AppIconFactory.CreateTrayIcon(nextState, isDark);
        }

        _trayIcon.ToolTipText = _trayPopoverViewModel.BuildTrayToolTip();
    }

    public static async Task<bool> PersistAutoRevertedLogLevelIfNeededAsync(
        ILoggingControlService loggingControl,
        IClipboardHistoryService historyService,
        CancellationToken ct = default)
    {
        if (loggingControl.EffectiveLevelSource != LogLevelSource.AutoReverted ||
            historyService.CurrentSettings.LogLevel < AppLogLevelOption.Debug)
        {
            return false;
        }

        await historyService.UpdateSettingsAsync(
            historyService.CurrentSettings with { LogLevel = AppLogLevelOption.Information },
            ct).ConfigureAwait(false);
        return true;
    }

    private void OnLoggingStateChangedForAutoRevert(object? sender, EventArgs e)
    {
        if (_loggingControl is null || _historyService is null || _shutdownCts.IsCancellationRequested)
        {
            return;
        }

        if (_loggingControl.EffectiveLevelSource == LogLevelSource.AutoReverted &&
            _historyService.CurrentSettings.LogLevel >= AppLogLevelOption.Debug)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await PersistAutoRevertedLogLevelIfNeededAsync(_loggingControl, _historyService, _shutdownCts.Token)
                        .ConfigureAwait(false);
                }
                catch
                {
                }
            });
        }
    }

    private void StopActiveHooksAndLanSync()
    {
        try { _clipboardMonitor?.Stop(); } catch { }
        try { _hotkeyService?.UnregisterAll(); } catch { }

        if (_lanSyncService is not null && _lanEventsAttached)
        {
            _lanSyncService.ClipReceivedFromPeer -= OnLanClipReceivedForAutoClipboard;
            _lanSyncService.PeersChanged -= OnLanPeersChangedForTrayMenu;
            _lanEventsAttached = false;
        }

        if (_lanSyncService is not null)
        {
            try
            {
                var lan = _lanSyncService;
                // Run StopAsync on a thread-pool task with bounded wait so ExclusiveAddressUse TCP/UDP ports
                // are released synchronously before spawning a restarted instance without UI-context deadlock.
                Task.Run(() => lan.StopAsync()).Wait(TimeSpan.FromSeconds(3));
            }
            catch (AggregateException aggEx)
            {
                _logger?.ShutdownLanStopFailed(aggEx.Flatten().InnerExceptions.FirstOrDefault() ?? aggEx);
            }
            catch (Exception ex)
            {
                _logger?.ShutdownLanStopFailed(ex);
            }
        }

        try { SqliteConnection.ClearAllPools(); } catch { }
        try { _loggingControl?.Flush(); } catch { }
    }

    private void RestoreActiveHooksAndLanSync()
    {
        if (_lanSyncService is not null && !_lanEventsAttached)
        {
            _lanSyncService.ClipReceivedFromPeer += OnLanClipReceivedForAutoClipboard;
            _lanSyncService.PeersChanged += OnLanPeersChangedForTrayMenu;
            _lanEventsAttached = true;
        }

        if (_historyService?.CurrentSettings is { LanSyncEnabled: true } s && _lanSyncService is not null)
        {
            _ = _lanSyncService.StartAsync(s.LanSyncPort, s.LanSyncSharedKey, s.LanDeviceName);
        }

        _ = SyncAllGlobalHotkeysAsync();
        _ = SyncPerClipHotkeysAsync();
        _clipboardMonitor?.Start();
    }

    private void RestartApplication()
    {
        var desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        var outcome = AppSessionOrchestrator.ExecuteRestartFlow(
            executablePath: Environment.ProcessPath,
            currentProcessId: Environment.ProcessId,
            isDesktopLifetimeAvailable: desktop is not null,
            restartInitiatedFlag: ref _restartInitiated,
            releaseResourcesBeforeSpawn: StopActiveHooksAndLanSync,
            startReplacementProcess: startInfo =>
            {
                using var started = Process.Start(startInfo);
                return started is not null;
            },
            releaseSingleInstanceAndShutdown: () =>
            {
                InstanceGuard?.Dispose();
                InstanceGuard = null;
                desktop?.Shutdown();
            },
            rollbackServices: _ => RestoreActiveHooksAndLanSync());

        if (!outcome.Started && !outcome.AlreadyInProgress && !string.IsNullOrWhiteSpace(outcome.ErrorMessage))
        {
            _mainViewModel?.NotifyStatus(outcome.ErrorMessage);
            if (_settingsWindow?.DataContext is SettingsViewModel settingsVm)
            {
                settingsVm.SetStatus(
                    outcome.ErrorMessage,
                    outcome.DevModeManualRestartRequired ? SettingsStatusSeverity.Warning : SettingsStatusSeverity.Error);
            }
        }
    }

    private bool TryLaunchDownloadedUpdateInstaller(string installerPath, out string? errorMessage)
    {
        var desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        return AppSessionOrchestrator.TryExecuteUpdateInstallerLaunch(
            appUpdateService: _appUpdateService,
            isDesktopLifetimeAvailable: desktop is not null,
            installerPath: installerPath,
            currentProcessId: Environment.ProcessId,
            restartInitiatedFlag: ref _restartInitiated,
            releaseResourcesBeforeSpawn: StopActiveHooksAndLanSync,
            startInstallerProcess: plan =>
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = plan.ExecutablePath,
                    Arguments = plan.ArgumentString,
                    UseShellExecute = plan.UseShellExecute,
                    WorkingDirectory = plan.WorkingDirectory
                };
                using var proc = Process.Start(startInfo);
                return proc is not null;
            },
            releaseSingleInstanceAndShutdown: () =>
            {
                InstanceGuard?.Dispose();
                InstanceGuard = null;
                desktop?.Shutdown();
            },
            rollbackServices: RestoreActiveHooksAndLanSync,
            logger: _logger,
            out errorMessage);
    }

    private void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        if (Interlocked.Exchange(ref _shutdownCleanupCompleted, 1) != 0)
        {
            return;
        }

        _logger?.ShutdownRequested();
        try { _shutdownCts.Cancel(); } catch (ObjectDisposedException) { }

        Dispatcher.UIThread.UnhandledException -= OnUiThreadUnhandledException;
        Loc.LanguageChanged -= OnGlobalLanguageChanged;
        if (_loggingControl is not null)
        {
            _loggingControl.LoggingStateChanged -= OnLoggingStateChangedForAutoRevert;
        }
        if (_pasteCoordinator is not null)
        {
            _pasteCoordinator.BlockedByElevation -= OnPasteBlockedByElevation;
        }
        if (_appUpdateService is not null)
        {
            _appUpdateService.UpdateCheckCompleted -= OnUpdateCheckCompletedForTrayMenu;
        }

        StopActiveHooksAndLanSync();

        try { _trayIcon?.Dispose(); } catch { }
        _trayIcon = null;

        _trayPopoverWindow?.AllowFinalClose();
        _trayPopoverWindow?.Close();
        _quickPasteWindow?.AllowFinalClose();
        _quickPasteWindow?.Close();
        _aboutDialog?.Close();
        _settingsWindow?.Close();
        _mainWindow?.AllowFinalClose();
        _mainWindow?.Close();

        _trayPopoverViewModel?.Dispose();
        _quickPasteViewModel?.Dispose();
        _mainViewModel?.Dispose();

        var sp = _serviceProvider;
        _serviceProvider = null;
        var disposeErr = ProcessRestartHelper.DisposeServiceProviderSafely(sp);
        if (disposeErr is not null)
        {
            _logger?.ShutdownLanStopFailed(disposeErr);
        }

        try { SqliteConnection.ClearAllPools(); } catch { }
        try { _loggingControl?.Flush(); } catch { }
        _ownedLoggingRuntime?.Dispose();
        _ownedLoggingRuntime = null;
        try { _hotkeyOrchestrator?.Dispose(); } catch { }
        try { _shutdownCts.Dispose(); } catch { }
    }
}
