using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NetClip.App.Services;
using NetClip.App.ViewModels;
using NetClip.App.Views;
using NetClip.Core.Abstractions;
using NetClip.Core.Models;
using NetClip.Core.Services;
using NetClip.Infrastructure.Data;
using NetClip.Infrastructure.Storage;
using NetClip.Platform.Windows;

namespace NetClip.App;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;
    private IClipboardHistoryService? _historyService;
    private IClipboardMonitor? _clipboardMonitor;
    private IGlobalHotkeyService? _hotkeyService;
    private IForegroundWindowService? _foregroundWindowService;
    private MainWindow? _mainWindow;
    private TrayPopoverWindow? _trayPopoverWindow;
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _togglePauseMenuItem;
    private string _dataDirectory = string.Empty;

    public static SingleInstanceGuard? InstanceGuard { get; set; }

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
        _dataDirectory = SqliteConnectionFactory.GetDefaultDataDirectory();
        var dbPath = Path.Combine(_dataDirectory, "netclip.db");
        var imagesDir = Path.Combine(_dataDirectory, "images");

        var services = new ServiceCollection();
        services.AddSingleton(new SqliteConnectionFactory(dbPath));
        services.AddSingleton<IClipboardRepository, SqliteClipboardRepository>();
        services.AddSingleton<ISettingsRepository, SqliteSettingsRepository>();
        services.AddSingleton<IImageStorageService>(_ => new LocalImageStorageService(imagesDir));
        services.AddSingleton<AvaloniaClipboardGateway>();
        services.AddSingleton<IClipboardGateway>(sp => sp.GetRequiredService<AvaloniaClipboardGateway>());

        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<WindowsMessageWindow>();
            services.AddSingleton<IClipboardMonitor, WindowsClipboardMonitor>();
            services.AddSingleton<IGlobalHotkeyService, WindowsGlobalHotkeyService>();
            services.AddSingleton<IForegroundWindowService, WindowsForegroundWindowService>();
            services.AddSingleton<IStartupRegistrationService, WindowsStartupService>();
        }
        else
        {
            services.AddSingleton<IClipboardMonitor>(_ => new PollingClipboardMonitor());
            services.AddSingleton<IGlobalHotkeyService, NoOpGlobalHotkeyService>();
            services.AddSingleton<IForegroundWindowService, NoOpForegroundWindowService>();
            services.AddSingleton<IStartupRegistrationService, NoOpStartupRegistrationService>();
        }

        services.AddSingleton<IClipboardHistoryService, ClipboardHistoryService>();
        services.AddSingleton<MainWindowViewModel>(sp => new MainWindowViewModel(
            sp.GetRequiredService<IClipboardHistoryService>(),
            sp.GetRequiredService<IImageStorageService>(),
            sp.GetRequiredService<IGlobalHotkeyService>(),
            sp.GetRequiredService<IStartupRegistrationService>(),
            _dataDirectory,
            uiPost: action => Dispatcher.UIThread.Post(action)));

        _serviceProvider = services.BuildServiceProvider();

        _historyService = _serviceProvider.GetRequiredService<IClipboardHistoryService>();
        _clipboardMonitor = _serviceProvider.GetRequiredService<IClipboardMonitor>();
        _hotkeyService = _serviceProvider.GetRequiredService<IGlobalHotkeyService>();
        _foregroundWindowService = _serviceProvider.GetRequiredService<IForegroundWindowService>();

        var mainVm = _serviceProvider.GetRequiredService<MainWindowViewModel>();
        var appIcon = AppIconFactory.CreateWindowIcon();

        _mainWindow = new MainWindow(mainVm, _foregroundWindowService) { Icon = appIcon };
        _trayPopoverWindow = new TrayPopoverWindow(mainVm, _foregroundWindowService) { Icon = appIcon };
        _trayPopoverWindow.OpenMainModeRequested += (_, mode) => _mainWindow?.ShowInMode(mode);

        mainVm.RequestExitApplication += (_, _) => desktop.Shutdown();

        var gateway = _serviceProvider.GetRequiredService<AvaloniaClipboardGateway>();
        gateway.AttachTopLevelProvider(() => _mainWindow);

        _historyService.SettingsChanged += (_, settings) => Dispatcher.UIThread.Post(() => ApplySettings(settings));

        SetupTrayIcon(desktop, appIcon);

        if (InstanceGuard is not null)
        {
            InstanceGuard.ActivationRequested += (_, _) =>
                Dispatcher.UIThread.Post(() => _mainWindow?.ShowInMode(AppScreenMode.Workbench));
        }

        _ = BootstrapAsync();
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

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ApplySettings(settings);
                // Show the 3-pane Liquid Glass Workbench on initial launch so the user sees the full workspace immediately
                _mainWindow?.ShowInMode(AppScreenMode.Workbench);
            });

            _clipboardMonitor.ClipboardChanged += async (_, _) =>
            {
                try
                {
                    await _historyService.CaptureCurrentClipboardAsync();
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[NetClip] Capture error: {ex.Message}");
                }
            };

            _hotkeyService.HotkeyPressed += (_, _) =>
            {
                var prevHwnd = _foregroundWindowService.CaptureForegroundWindow();
                Dispatcher.UIThread.Post(() =>
                {
                    _trayPopoverWindow?.Hide();
                    _mainWindow?.ToggleFloatingPanel(prevHwnd, AppScreenMode.QuickPaste);
                });
            };

            _hotkeyService.Register(settings.HotkeyModifiers, settings.HotkeyKey);
            _clipboardMonitor.Start();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[NetClip] Bootstrap failed: {ex}");
        }
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop, WindowIcon icon)
    {
        var openQuickItem = new NativeMenuItem("打开快捷粘贴悬浮窗");
        openQuickItem.Click += (_, _) => _mainWindow?.ShowInMode(AppScreenMode.QuickPaste);

        var openWorkbenchItem = new NativeMenuItem("打开剪贴板工作台");
        openWorkbenchItem.Click += (_, _) => _mainWindow?.ShowInMode(AppScreenMode.Workbench);

        var groupsItem = new NativeMenuItem("分组与自动归类规则...");
        groupsItem.Click += (_, _) => _mainWindow?.ShowInMode(AppScreenMode.GroupsRules);

        _togglePauseMenuItem = new NativeMenuItem("暂停剪贴板监听");
        _togglePauseMenuItem.Click += async (_, _) =>
        {
            if (_historyService is null) return;
            var s = _historyService.CurrentSettings;
            await _historyService.UpdateSettingsAsync(s with { CaptureEnabled = !s.CaptureEnabled });
        };

        var settingsItem = new NativeMenuItem("偏好设置与快捷键...");
        settingsItem.Click += (_, _) => _mainWindow?.ShowInMode(AppScreenMode.Preferences);

        var exitItem = new NativeMenuItem("退出 NetClip");
        exitItem.Click += (_, _) => desktop.Shutdown();

        var menu = new NativeMenu();
        menu.Items.Add(openQuickItem);
        menu.Items.Add(openWorkbenchItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(groupsItem);
        menu.Items.Add(_togglePauseMenuItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new TrayIcon
        {
            Icon = icon,
            ToolTipText = "NetClip · Liquid Glass 剪贴板",
            Menu = menu,
            IsVisible = true
        };
        // Left-clicking tray icon opens the Stitch glassclip_3 Liquid Glass Tray Popover
        _trayIcon.Clicked += (_, _) => _trayPopoverWindow?.ToggleNearTray();

        TrayIcon.SetIcons(this, new TrayIcons { _trayIcon });
    }

    private void ApplySettings(AppSettings settings)
    {
        RequestedThemeVariant = settings.ThemeMode switch
        {
            AppThemeMode.Dark => ThemeVariant.Dark,
            AppThemeMode.Light => ThemeVariant.Light,
            _ => ThemeVariant.Default
        };

        if (_togglePauseMenuItem is not null)
        {
            _togglePauseMenuItem.Header = settings.CaptureEnabled ? "暂停剪贴板监听" : "恢复剪贴板监听";
        }

        if (_trayIcon is not null)
        {
            var status = settings.CaptureEnabled ? settings.FormatHotkeyDisplay() : "已暂停监听";
            _trayIcon.ToolTipText = $"NetClip ({status})";
        }
    }

    private void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        _clipboardMonitor?.Stop();
        _hotkeyService?.Unregister();
        _trayIcon?.Dispose();
        _trayPopoverWindow?.ForceCloseForShutdown();
        _mainWindow?.ForceCloseForShutdown();
        _serviceProvider?.Dispose();
    }
}
