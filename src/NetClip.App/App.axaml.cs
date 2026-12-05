using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Logging;
using NetClip.Infrastructure.Storage;
using NetClip.Infrastructure.Sync;
using NetClip.Platform.Windows;

namespace NetClip.App;

public partial class App : Application
{
    private const string LogCategory = nameof(App);

    private ServiceProvider? _serviceProvider;
    private IAppLogger? _logger;
    private IClipboardHistoryService? _historyService;
    private IClipboardGateway? _clipboardGateway;
    private IClipboardMonitor? _clipboardMonitor;
    private IGlobalHotkeyService? _hotkeyService;
    private IForegroundWindowService? _foregroundWindowService;
    private IDataTransferService? _dataTransferService;
    private IStartupRegistrationService? _startupService;
    private ILanSyncService? _lanSyncService;
    private IOcrService _ocrService = PluggablePlaceholderOcrService.Instance;
    private PasteExecutionCoordinator? _pasteCoordinator;

    private MainWindow? _mainWindow;
    private QuickPasteWindow? _quickPasteWindow;
    private TrayPopoverWindow? _trayPopoverWindow;
    private SettingsWindow? _settingsWindow;
    private MainWindowViewModel? _mainViewModel;
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _togglePauseMenuItem;
    private ResolvedStoragePaths? _storagePaths;

    private readonly SemaphoreSlim _hotkeySyncGate = new(1, 1);
    private readonly CancellationTokenSource _shutdownCts = new();

    public static SingleInstanceGuard? InstanceGuard { get; set; }
    public static IAppLogger? StartupLogger { get; set; }
    public static ResolvedStoragePaths? ResolvedStoragePaths { get; set; }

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
        _storagePaths = ResolvedStoragePaths ?? StoragePathResolver.Resolve();
        Directory.CreateDirectory(_storagePaths.DataDirectory);

        var services = new ServiceCollection();
        if (StartupLogger is not null)
        {
            services.AddSingleton<IAppLogger>(StartupLogger);
        }
        else
        {
            services.AddSingleton<IAppLogger>(_ => new RollingFileLogger(_storagePaths.LogsDirectory));
        }

        services.AddSingleton(_storagePaths);
        services.AddSingleton(new SqliteConnectionFactory(_storagePaths.DatabasePath));
        services.AddSingleton<IClipboardRepository, SqliteClipboardRepository>();
        services.AddSingleton<ISettingsRepository, SqliteSettingsRepository>();
        services.AddSingleton<ILanPeerRepository, SqliteLanPeerRepository>();
        services.AddSingleton<IImageStorageService>(_ => new LocalImageStorageService(_storagePaths.ImagesDirectory));
        services.AddSingleton<IDataTransferService, DataTransferService>();
        services.AddSingleton<IOcrService>(_ => PluggablePlaceholderOcrService.Instance);
        services.AddSingleton<AvaloniaClipboardGateway>();
        services.AddSingleton<IClipboardGateway>(sp => sp.GetRequiredService<AvaloniaClipboardGateway>());

        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<WindowsMessageWindow>();
            services.AddSingleton<IClipboardMonitor, WindowsClipboardMonitor>();
            services.AddSingleton<IClipboardPrivacyInspector, WindowsClipboardPrivacyInspector>();
            services.AddSingleton<IRichClipboardFormatService, WindowsRichClipboardFormatService>();
            services.AddSingleton<IGlobalHotkeyService, WindowsGlobalHotkeyService>();
            services.AddSingleton<IForegroundWindowService, WindowsForegroundWindowService>();
            services.AddSingleton<IStartupRegistrationService, WindowsStartupService>();
        }
        else
        {
            services.AddSingleton<IClipboardMonitor>(_ => new PollingClipboardMonitor());
            services.AddSingleton<IClipboardPrivacyInspector>(NullClipboardPrivacyInspector.Instance);
            services.AddSingleton<IRichClipboardFormatService>(NullRichClipboardFormatService.Instance);
            services.AddSingleton<IGlobalHotkeyService, NoOpGlobalHotkeyService>();
            services.AddSingleton<IForegroundWindowService, NoOpForegroundWindowService>();
            services.AddSingleton<IStartupRegistrationService, NoOpStartupRegistrationService>();
        }

        services.AddSingleton<IClipboardHistoryService, ClipboardHistoryService>();
        services.AddSingleton<ILanSyncService, LanSyncService>();
        services.AddSingleton<PasteExecutionCoordinator>();
        services.AddSingleton<MainWindowViewModel>(sp => new MainWindowViewModel(
            sp.GetRequiredService<IClipboardHistoryService>(),
            sp.GetRequiredService<IImageStorageService>(),
            sp.GetRequiredService<IGlobalHotkeyService>(),
            sp.GetRequiredService<IStartupRegistrationService>(),
            _storagePaths.DataDirectory,
            uiPost: action => Dispatcher.UIThread.Post(action),
            dataTransferService: sp.GetRequiredService<IDataTransferService>(),
            storagePaths: _storagePaths));

        _serviceProvider = services.BuildServiceProvider();

        _logger = _serviceProvider.GetRequiredService<IAppLogger>();
        _historyService = _serviceProvider.GetRequiredService<IClipboardHistoryService>();
        _clipboardGateway = _serviceProvider.GetRequiredService<IClipboardGateway>();
        _clipboardMonitor = _serviceProvider.GetRequiredService<IClipboardMonitor>();
        _hotkeyService = _serviceProvider.GetRequiredService<IGlobalHotkeyService>();
        _foregroundWindowService = _serviceProvider.GetRequiredService<IForegroundWindowService>();
        _dataTransferService = _serviceProvider.GetRequiredService<IDataTransferService>();
        _startupService = _serviceProvider.GetRequiredService<IStartupRegistrationService>();
        _lanSyncService = _serviceProvider.GetRequiredService<ILanSyncService>();
        _ocrService = _serviceProvider.GetRequiredService<IOcrService>();
        _pasteCoordinator = _serviceProvider.GetRequiredService<PasteExecutionCoordinator>();
        _pasteCoordinator.BlockedByElevation += OnPasteBlockedByElevation;

        Dispatcher.UIThread.UnhandledException += OnUiThreadUnhandledException;

        _mainViewModel = _serviceProvider.GetRequiredService<MainWindowViewModel>();
        _mainViewModel.AttachFluentServices(_lanSyncService, _ocrService);

        var appIcon = AppIconFactory.CreateWindowIcon();
        _mainWindow = new MainWindow(_mainViewModel, _foregroundWindowService, _dataTransferService) { Icon = appIcon };
        _quickPasteWindow = new QuickPasteWindow(_mainViewModel, _foregroundWindowService, _historyService) { Icon = appIcon };
        _trayPopoverWindow = new TrayPopoverWindow(_mainViewModel, _foregroundWindowService) { Icon = appIcon };

        ThemeAppearanceService.RegisterWindow(_mainWindow);
        ThemeAppearanceService.RegisterWindow(_quickPasteWindow);
        ThemeAppearanceService.RegisterWindow(_trayPopoverWindow);

        WireViewModelEvents(desktop);

        var gateway = _serviceProvider.GetRequiredService<AvaloniaClipboardGateway>();
        gateway.AttachTopLevelProvider(() => _mainWindow);

        _historyService.SettingsChanged += (_, settings) =>
        {
            Dispatcher.UIThread.Post(() => ApplySettings(settings));
            _ = SyncAllGlobalHotkeysAsync();
        };
        _historyService.HistoryChanged += (_, _) => _ = SyncPerClipHotkeysAsync();

        SetupTrayIcon(desktop, appIcon);

        if (InstanceGuard is not null)
        {
            InstanceGuard.ActivationRequested += (_, _) =>
                Dispatcher.UIThread.Post(() => _mainWindow?.ShowWorkbench());
        }

        _ = BootstrapAsync();
    }

    private void WireViewModelEvents(IClassicDesktopStyleApplicationLifetime desktop)
    {
        if (_mainViewModel is null) return;

        _mainViewModel.RequestExitApplication += (_, _) => desktop.Shutdown();

        _mainViewModel.OpenWorkbenchWindowRequested += (_, _) =>
        {
            _quickPasteWindow?.Hide();
            _mainWindow?.ShowWorkbench();
        };

        _mainViewModel.OpenQuickPasteWindowRequested += (_, _) =>
        {
            var hwnd = _foregroundWindowService?.CaptureForegroundWindow() ?? nint.Zero;
            var appName = _foregroundWindowService?.GetProcessNameForWindow(hwnd);
            _quickPasteWindow?.ShowForQuickPaste(hwnd, appName);
        };

        _mainViewModel.OpenSettingsWindowRequested += (_, tabKey) => ShowSettingsWindow(tabKey ?? "general");
        _mainViewModel.OpenClipEditorRequested += async (_, entry) => await ShowClipEditorAsync(entry);
        _mainViewModel.OpenLightboxRequested += async (_, entryVm) => await ShowLightboxAsync(entryVm);
        _mainViewModel.OpenLanPairingRequested += async (_, _) => await ShowLanPairingDialogAsync(GetBestActiveOwner());
        _mainViewModel.OpenOnboardingRequested += async (_, _) => await ShowOnboardingWindowAsync(isManualOpen: true);

        _mainViewModel.HideAndPasteRequested += async (_, e) =>
        {
            var targetHwnd = _quickPasteWindow?.IsVisible == true
                ? _quickPasteWindow.CapturedTargetWindowHandle
                : nint.Zero;

            var autoHide = _historyService?.CurrentSettings.AutoHideQuickPasteAfterPaste ?? true;
            if (_quickPasteWindow?.IsVisible == true && autoHide && !(_mainViewModel?.IsAlwaysOpenLocked ?? false))
            {
                _quickPasteWindow.Hide();
            }

            if (e.AutoPaste && targetHwnd != nint.Zero && _foregroundWindowService is not null && _historyService is not null)
            {
                var targetProc = _foregroundWindowService.GetProcessNameForWindow(targetHwnd);
                var shortcut = _historyService.CurrentSettings.ResolvePasteShortcut(targetProc);
                var delay = _historyService.CurrentSettings.PasteDelayMs;
                await _foregroundWindowService.RestoreAndPasteAsync(targetHwnd, shortcut, delay);
            }
        };
    }

    private Window? GetBestActiveOwner()
    {
        if (_settingsWindow is { IsVisible: true }) return _settingsWindow;
        if (_quickPasteWindow is { IsVisible: true }) return _quickPasteWindow;
        if (_mainWindow is { IsVisible: true }) return _mainWindow;
        return null;
    }

    private void ShowSettingsWindow(string tabKey)
    {
        if (_historyService is null || _lanSyncService is null || _dataTransferService is null ||
            _startupService is null || _storagePaths is null)
        {
            return;
        }

        if (_settingsWindow is { IsVisible: true })
        {
            if (_settingsWindow.DataContext is SettingsViewModel existingVm)
            {
                existingVm.SelectTabCommand.Execute(tabKey);
            }

            _settingsWindow.Activate();
            return;
        }

        var vm = new SettingsViewModel(
            _historyService,
            _lanSyncService,
            _dataTransferService,
            _startupService,
            _storagePaths,
            _hotkeyService);
        vm.SelectTabCommand.Execute(tabKey);
        vm.RequestOpenLanPairing += async (_, _) =>
        {
            await ShowLanPairingDialogAsync(_settingsWindow);
            await vm.RefreshDynamicMetricsAsync();
        };
        vm.StatusFeedback += (_, msg) => _mainViewModel?.NotifyStatus(msg);

        _settingsWindow = new SettingsWindow(vm);
        ThemeAppearanceService.RegisterWindow(_settingsWindow, _historyService.CurrentSettings);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private async Task ShowClipEditorAsync(ClipboardEntry? entryToEdit)
    {
        if (_historyService is null) return;
        var groups = await _historyService.GetGroupsAsync();
        var vm = new ClipEditorViewModel(_historyService, groups, entryToEdit);
        var dialog = new ClipEditorDialog(vm);
        ThemeAppearanceService.RegisterWindow(dialog, _historyService.CurrentSettings);

        var owner = GetBestActiveOwner();
        if (owner is not null)
        {
            await dialog.ShowDialog<ClipboardEntry?>(owner);
        }
        else
        {
            dialog.Show();
        }
    }

    private async Task ShowLightboxAsync(ClipboardEntryViewModel entryVm)
    {
        if (_historyService is null) return;
        var vm = new LightboxViewModel(entryVm, _ocrService, _historyService);
        vm.RequestPasteImage += (_, entry) =>
        {
            if (_mainViewModel is not null)
            {
                _mainViewModel.SelectedEntry = entry;
                _mainViewModel.PasteSelectedCommand.Execute(null);
            }
        };
        vm.RequestSaveAsPng += (_, entry) =>
        {
            _mainViewModel?.RequestSaveImageAsCommand.Execute(entry);
        };

        var lightbox = new QuickPasteLightboxWindow(vm);
        ThemeAppearanceService.RegisterWindow(lightbox, _historyService.CurrentSettings);
        var owner = GetBestActiveOwner();
        if (owner is not null)
        {
            await lightbox.ShowDialog(owner);
        }
        else
        {
            lightbox.Show();
        }
    }

    private async Task ShowLanPairingDialogAsync(Window? owner)
    {
        if (_lanSyncService is null || _historyService is null) return;
        var s = _historyService.CurrentSettings;
        var vm = new LanPeerPairingViewModel(_lanSyncService, s.LanSyncSharedKey, s.LanSyncPort);
        var dialog = new LanPeerPairingDialog(vm);
        ThemeAppearanceService.RegisterWindow(dialog, s);

        if (owner is not null)
        {
            await dialog.ShowDialog<LanPeer?>(owner);
        }
        else
        {
            dialog.Show();
        }

        if (_mainViewModel is not null)
        {
            await _mainViewModel.RefreshLanPeersAsync();
        }
    }

    private async Task ShowOnboardingWindowAsync(bool isManualOpen)
    {
        if (_historyService is null || _startupService is null || _lanSyncService is null || _dataTransferService is null)
        {
            return;
        }

        var vm = new OnboardingViewModel(_historyService, _startupService, _lanSyncService, _dataTransferService);
        var win = new OnboardingWindow(vm);
        ThemeAppearanceService.RegisterWindow(win, _historyService.CurrentSettings);

        var tcs = new TaskCompletionSource<bool>();
        win.Closed += (_, _) => tcs.TrySetResult(win.MinimizeToTray);
        win.Show();
        win.Activate();

        var minimizeToTray = await tcs.Task;
        if (!minimizeToTray && !isManualOpen)
        {
            _mainWindow?.ShowWorkbench();
        }
    }

    private async Task BootstrapAsync()
    {
        if (_historyService is null || _clipboardMonitor is null || _hotkeyService is null || _foregroundWindowService is null)
        {
            return;
        }

        try
        {
            await _historyService.InitializeAsync();
            var settings = _historyService.CurrentSettings;

            if (settings.LanSyncEnabled && _lanSyncService is not null)
            {
                await _lanSyncService.StartAsync(settings.LanSyncPort, settings.LanSyncSharedKey, settings.LanDeviceName);
            }

            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                ApplySettings(settings);
                if (!settings.HasCompletedOnboarding)
                {
                    await ShowOnboardingWindowAsync(isManualOpen: false);
                }
                else
                {
                    _mainWindow?.ShowWorkbench();
                }
            });

            _clipboardMonitor.ClipboardChanged += async (_, _) =>
            {
                try
                {
                    var captured = await _historyService.CaptureCurrentClipboardAsync();
                    if (captured is not null && !captured.IsFromLan &&
                        _historyService.CurrentSettings.LanSyncEnabled &&
                        _lanSyncService is not null)
                    {
                        _ = _lanSyncService.BroadcastClipAsync(captured);
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogError(LogCategory, "Clipboard capture failed.", ex);
                }
            };

            _hotkeyService.NamedHotkeyPressed += OnNamedHotkeyPressed;
            await SyncAllGlobalHotkeysAsync();
            await SyncPerClipHotkeysAsync();

            _clipboardMonitor.Start();
            _ = RunStartupOrphanImageCleanupAsync(_shutdownCts.Token);
            _logger?.LogInfo(LogCategory, $"Bootstrap complete. DB='{_storagePaths?.DatabasePath}'.");
        }
        catch (Exception ex)
        {
            _logger?.LogFatal(LogCategory, "Application bootstrap failed.", ex);
        }
    }

    private async Task RunStartupOrphanImageCleanupAsync(CancellationToken ct)
    {
        if (_historyService is null) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
            await _historyService.CleanupOrphanImagesAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // Ignore cancellation/cleanup errors
        }
    }

    private void OnNamedHotkeyPressed(object? sender, HotkeyPressedEventArgs e)
    {
        if (_foregroundWindowService is null) return;
        var prevHwnd = _foregroundWindowService.CaptureForegroundWindow();
        var procName = _foregroundWindowService.GetProcessNameForWindow(prevHwnd);

        if (string.Equals(e.ActionId, HotkeyActionIds.QuickPaste, StringComparison.Ordinal))
        {
            Dispatcher.UIThread.Post(() =>
            {
                _trayPopoverWindow?.Hide();
                if (_quickPasteWindow?.IsVisible == true)
                {
                    _quickPasteWindow.Hide();
                }
                else
                {
                    _quickPasteWindow?.ShowForQuickPaste(prevHwnd, procName);
                }
            });
            return;
        }

        if (string.Equals(e.ActionId, HotkeyActionIds.Workbench, StringComparison.Ordinal))
        {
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
                    _mainWindow?.ShowWorkbench();
                }
            });
            return;
        }

        if (string.Equals(e.ActionId, HotkeyActionIds.PlainTextPaste, StringComparison.Ordinal))
        {
            _ = ExecutePlainTextGlobalPasteAsync(prevHwnd);
            return;
        }

        if (string.Equals(e.ActionId, HotkeyActionIds.PauseCapture, StringComparison.Ordinal))
        {
            Dispatcher.UIThread.Post(() => _mainViewModel?.ToggleMonitoringCaptureCommand.Execute(null));
            return;
        }

        if (HotkeyActionIds.TryParseClipId(e.ActionId, out var clipId))
        {
            _ = ExecuteDirectClipHotkeyPasteAsync(clipId, prevHwnd);
        }
    }

    private void OnPasteBlockedByElevation(object? sender, PasteBlockedByElevationEventArgs e)
    {
        Dispatcher.UIThread.Post(() => _mainViewModel?.NotifyStatus(e.UserMessage));
    }

    private void OnUiThreadUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger?.LogError("UIThread", "Unhandled Avalonia UI thread exception.", e.Exception);
    }

    private async Task ExecutePlainTextGlobalPasteAsync(nint targetHwnd)
    {
        if (_clipboardGateway is null || _pasteCoordinator is null) return;
        try
        {
            var payload = await _clipboardGateway.ReadAsync();
            var plainText = payload?.ContentType == ClipboardContentType.Files
                ? string.Join('\n', payload.FilePaths)
                : payload?.TextContent;
            if (!string.IsNullOrEmpty(plainText))
            {
                await _pasteCoordinator.PasteTransientTextToTargetAsync(plainText, targetHwnd, allowAutoPaste: true);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(LogCategory, "Global plain-text paste failed.", ex);
        }
    }

    private async Task ExecuteDirectClipHotkeyPasteAsync(long clipId, nint targetHwnd)
    {
        if (_historyService is null || _pasteCoordinator is null) return;
        try
        {
            var entry = await _historyService.GetByIdAsync(clipId);
            if (entry is not null)
            {
                await _pasteCoordinator.PasteEntryToTargetAsync(entry, targetHwnd, allowAutoPaste: true);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(LogCategory, $"Direct clip hotkey paste failed for #{clipId}.", ex);
        }
    }

    private async Task SyncAllGlobalHotkeysAsync()
    {
        if (_hotkeyService is null || _historyService is null) return;

        await _hotkeySyncGate.WaitAsync();
        try
        {
            var s = _historyService.CurrentSettings;

            RegisterOrUnregister(HotkeyActionIds.QuickPaste, s.HotkeyModifiers, s.HotkeyKey);
            RegisterOrUnregister(HotkeyActionIds.Workbench, s.WorkbenchHotkeyModifiers, s.WorkbenchHotkeyKey);
            RegisterOrUnregister(HotkeyActionIds.PlainTextPaste, s.PlainTextPasteHotkeyModifiers, s.PlainTextPasteHotkeyKey);
            RegisterOrUnregister(HotkeyActionIds.PauseCapture, s.PauseCaptureHotkeyModifiers, s.PauseCaptureHotkeyKey);
        }
        finally
        {
            _hotkeySyncGate.Release();
        }
    }

    private void RegisterOrUnregister(string actionId, HotkeyModifiers modifiers, string key)
    {
        if (_hotkeyService is null) return;

        if (modifiers != HotkeyModifiers.None && !string.IsNullOrWhiteSpace(key))
        {
            var res = _hotkeyService.RegisterNamed(actionId, modifiers, key);
            Dispatcher.UIThread.Post(() => _mainViewModel?.ReportHotkeyRegistrationStatus(actionId, res));
        }
        else
        {
            _hotkeyService.UnregisterNamed(actionId);
            Dispatcher.UIThread.Post(() => _mainViewModel?.ReportHotkeyDisabled(actionId));
        }
    }

    private async Task SyncPerClipHotkeysAsync()
    {
        if (_hotkeyService is null || _historyService is null) return;

        await _hotkeySyncGate.WaitAsync();
        try
        {
            _hotkeyService.UnregisterByPrefix(HotkeyActionIds.ClipPrefix);
            var boundEntries = await _historyService.GetEntriesWithHotkeysAsync();
            foreach (var entry in boundEntries)
            {
                if (HotkeyParser.TryParseGesture(entry.HotkeyGesture, out var mods, out var key))
                {
                    _ = _hotkeyService.RegisterNamed(HotkeyActionIds.ForClip(entry.Id), mods, key);
                }
            }
        }
        finally
        {
            _hotkeySyncGate.Release();
        }
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop, WindowIcon icon)
    {
        var openQuickItem = new NativeMenuItem("打开快捷粘贴弹窗 (Ctrl+~)");
        openQuickItem.Click += (_, _) => _mainViewModel?.RequestOpenQuickPasteWindowCommand.Execute(null);

        var openWorkbenchItem = new NativeMenuItem("打开完整管理主窗口 (Ctrl+Alt+V)");
        openWorkbenchItem.Click += (_, _) => _mainWindow?.ShowWorkbench();

        _togglePauseMenuItem = new NativeMenuItem("暂停剪贴板监听");
        _togglePauseMenuItem.Click += (_, _) => _mainViewModel?.ToggleMonitoringCaptureCommand.Execute(null);

        var settingsItem = new NativeMenuItem("全局设置与快捷键 (Ctrl+,)");
        settingsItem.Click += (_, _) => ShowSettingsWindow("general");

        var exitItem = new NativeMenuItem("退出 NetClip");
        exitItem.Click += (_, _) => desktop.Shutdown();

        var menu = new NativeMenu();
        menu.Items.Add(openQuickItem);
        menu.Items.Add(openWorkbenchItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_togglePauseMenuItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new TrayIcon
        {
            Icon = icon,
            ToolTipText = "NetClip · Fluent 开发者剪贴板",
            Menu = menu,
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => _trayPopoverWindow?.ToggleNearTray();

        TrayIcon.SetIcons(this, new TrayIcons { _trayIcon });
    }

    private void ApplySettings(AppSettings settings)
    {
        ThemeAppearanceService.ApplyAll(settings);

        var isTemporarilyPaused = _historyService?.CapturePausedUntilUtc.HasValue == true;
        var isActivelyListening = settings.CaptureEnabled && !isTemporarilyPaused;

        if (_togglePauseMenuItem is not null)
        {
            _togglePauseMenuItem.Header = isActivelyListening ? "暂停剪贴板监听" : "恢复剪贴板监听";
        }

        if (_trayIcon is not null)
        {
            var status = isActivelyListening ? settings.FormatHotkeyDisplay() : "已暂停监听";
            _trayIcon.ToolTipText = $"NetClip ({status})";
        }
    }

    private void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        _logger?.LogInfo(LogCategory, "Shutdown requested; releasing services and native hooks.");
        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
        Dispatcher.UIThread.UnhandledException -= OnUiThreadUnhandledException;
        if (_pasteCoordinator is not null)
        {
            _pasteCoordinator.BlockedByElevation -= OnPasteBlockedByElevation;
        }

        _clipboardMonitor?.Stop();
        _hotkeyService?.UnregisterAll();
        try { _lanSyncService?.StopAsync().GetAwaiter().GetResult(); } catch { }
        _trayIcon?.Dispose();

        _trayPopoverWindow?.AllowFinalClose();
        _trayPopoverWindow?.Close();
        _quickPasteWindow?.AllowFinalClose();
        _quickPasteWindow?.Close();
        _settingsWindow?.Close();
        _mainWindow?.AllowFinalClose();
        _mainWindow?.Close();

        _serviceProvider?.Dispose();
        _hotkeySyncGate.Dispose();
    }
}
