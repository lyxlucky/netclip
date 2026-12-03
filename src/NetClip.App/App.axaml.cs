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
    private SettingsWindow? _settingsWindow;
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
        }
        else
        {
            services.AddSingleton<IClipboardMonitor>(_ => new PollingClipboardMonitor());
            services.AddSingleton<IGlobalHotkeyService, NoOpGlobalHotkeyService>();
            services.AddSingleton<IForegroundWindowService, NoOpForegroundWindowService>();
        }

        services.AddSingleton<IClipboardHistoryService, ClipboardHistoryService>();
        services.AddSingleton<MainWindowViewModel>(sp => new MainWindowViewModel(
            sp.GetRequiredService<IClipboardHistoryService>(),
            sp.GetRequiredService<IImageStorageService>(),
            uiPost: action => Dispatcher.UIThread.Post(action)));

        _serviceProvider = services.BuildServiceProvider();

        _historyService = _serviceProvider.GetRequiredService<IClipboardHistoryService>();
        _clipboardMonitor = _serviceProvider.GetRequiredService<IClipboardMonitor>();
        _hotkeyService = _serviceProvider.GetRequiredService<IGlobalHotkeyService>();
        _foregroundWindowService = _serviceProvider.GetRequiredService<IForegroundWindowService>();

        var mainVm = _serviceProvider.GetRequiredService<MainWindowViewModel>();
        _mainWindow = new MainWindow(mainVm, _foregroundWindowService);
        var appIcon = AppIconFactory.CreateWindowIcon();
        _mainWindow.Icon = appIcon;

        var gateway = _serviceProvider.GetRequiredService<AvaloniaClipboardGateway>();
        gateway.AttachTopLevelProvider(() => _mainWindow);

        mainVm.OpenSettingsRequested += (_, _) => OpenSettingsDialog();
        _historyService.SettingsChanged += (_, settings) => Dispatcher.UIThread.Post(() => ApplySettings(settings));

        SetupTrayIcon(desktop, appIcon);

        if (InstanceGuard is not null)
        {
            InstanceGuard.ActivationRequested += (_, _) =>
                Dispatcher.UIThread.Post(() => _mainWindow?.ShowFloatingPanel());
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
            Console.WriteLine($"[NetClip] SQLite initialized at {_dataDirectory}");

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ApplySettings(settings);
                _mainWindow?.ShowFloatingPanel();
                Console.WriteLine($"[NetClip] MainWindow shown: Visible={_mainWindow?.IsVisible}, Pos={_mainWindow?.Position}");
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
                Dispatcher.UIThread.Post(() => _mainWindow?.ToggleFloatingPanel(prevHwnd));
            };

            var hkResult = _hotkeyService.Register(settings.HotkeyModifiers, settings.HotkeyKey);
            Console.WriteLine($"[NetClip] Hotkey {settings.FormatHotkeyDisplay()} registered: {hkResult.Success} {hkResult.ErrorMessage}");
            _clipboardMonitor.Start();
            Console.WriteLine("[NetClip] Clipboard monitor started.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[NetClip] Bootstrap failed: {ex}");
        }
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop, WindowIcon icon)
    {
        var openItem = new NativeMenuItem("打开剪贴板面板");
        openItem.Click += (_, _) => _mainWindow?.ShowFloatingPanel();

        _togglePauseMenuItem = new NativeMenuItem("暂停剪贴板监听");
        _togglePauseMenuItem.Click += async (_, _) =>
        {
            if (_historyService is null) return;
            var s = _historyService.CurrentSettings;
            await _historyService.UpdateSettingsAsync(s with { CaptureEnabled = !s.CaptureEnabled });
        };

        var settingsItem = new NativeMenuItem("偏好设置...");
        settingsItem.Click += (_, _) => OpenSettingsDialog();

        var clearItem = new NativeMenuItem("清空未置顶历史");
        clearItem.Click += async (_, _) =>
        {
            if (_historyService is not null)
            {
                await _historyService.ClearUnpinnedAsync();
            }
        };

        var exitItem = new NativeMenuItem("退出 NetClip");
        exitItem.Click += (_, _) => desktop.Shutdown();

        var menu = new NativeMenu();
        menu.Items.Add(openItem);
        menu.Items.Add(_togglePauseMenuItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(settingsItem);
        menu.Items.Add(clearItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new TrayIcon
        {
            Icon = icon,
            ToolTipText = "NetClip 剪贴板助手",
            Menu = menu,
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => _mainWindow?.ToggleFloatingPanel();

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

    private void OpenSettingsDialog()
    {
        if (_historyService is null || _hotkeyService is null || _foregroundWindowService is null)
        {
            return;
        }

        if (_settingsWindow is not null)
        {
            BringSettingsWindowToFront(_settingsWindow);
            return;
        }

        _mainWindow?.SetSuppressAutoHide(true);
        var vm = new SettingsWindowViewModel(_historyService, _hotkeyService, _dataDirectory);
        _settingsWindow = new SettingsWindow(vm)
        {
            Icon = _mainWindow?.Icon,
            Topmost = true
        };
        _settingsWindow.Opened += (_, _) =>
        {
            if (_settingsWindow is not null)
            {
                BringSettingsWindowToFront(_settingsWindow);
            }
        };
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            _mainWindow?.SetSuppressAutoHide(false);
        };

        if (_mainWindow is not null && _mainWindow.IsVisible)
        {
            _settingsWindow.Show(_mainWindow);
        }
        else
        {
            _settingsWindow.Show();
        }

        BringSettingsWindowToFront(_settingsWindow);
    }

    private void BringSettingsWindowToFront(SettingsWindow window)
    {
        window.WindowState = WindowState.Normal;
        window.Topmost = true;
        window.Activate();

        var hwnd = window.TryGetPlatformHandle()?.Handle ?? 0;
        if (hwnd != 0)
        {
            _foregroundWindowService?.BringWindowToFront(hwnd);
        }
    }

    private void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        _clipboardMonitor?.Stop();
        _hotkeyService?.Unregister();
        _trayIcon?.Dispose();
        _settingsWindow?.Close();
        _mainWindow?.ForceCloseForShutdown();
        _serviceProvider?.Dispose();
    }
}
