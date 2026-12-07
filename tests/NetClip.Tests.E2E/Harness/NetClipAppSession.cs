using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Tools;
using FlaUI.UIA3;
using Microsoft.Data.Sqlite;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Infrastructure.Data;

namespace NetClip.Tests.E2E.Harness;

/// <summary>
/// Manages an isolated, hermetic <c>NetClip.exe</c> desktop process driven by FlaUI UIA3.
/// Every session owns a unique temporary <c>--data-dir</c> and <c>--instance-id</c> so E2E tests
/// never touch the user's real database or collide with any running NetClip instance.
/// </summary>
internal sealed class NetClipAppSession : IDisposable
{
    public static readonly TimeSpan DefaultLaunchTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultWindowTimeout = TimeSpan.FromSeconds(18);

    private static readonly AsyncLocal<NetClipAppSession?> ActiveSession = new();

    private readonly NetClipAppSession? _previousSession;
    private readonly bool _ownsDataDirectory;
    private bool _disposed;

    public string TestName { get; }
    public string DataDirectory { get; }
    public string DatabasePath => Path.Combine(DataDirectory, "netclip.db");
    public string LogsDirectory => Path.Combine(DataDirectory, "logs");
    public string InstanceId { get; }
    public string ExecutablePath { get; }

    public UIA3Automation Automation { get; }
    public Application? Application { get; private set; }

    private NetClipAppSession(
        string dataDirectory,
        string instanceId,
        string executablePath,
        bool ownsDataDirectory,
        string testName)
    {
        TestName = string.IsNullOrWhiteSpace(testName) ? "UnknownE2ETest" : testName;
        DataDirectory = dataDirectory;
        InstanceId = instanceId;
        ExecutablePath = executablePath;
        _ownsDataDirectory = ownsDataDirectory;
        Directory.CreateDirectory(DataDirectory);
        Automation = new UIA3Automation();
        _previousSession = ActiveSession.Value;
        ActiveSession.Value = this;
    }

    public static NetClipAppSession Create(
        string? existingDataDirectory = null,
        string? instanceId = null,
        [CallerMemberName] string? testName = null)
    {
        var ownsDir = string.IsNullOrWhiteSpace(existingDataDirectory);
        var dataDir = ownsDir
            ? Path.Combine(Path.GetTempPath(), $"NetClip_E2E_{Guid.NewGuid():N}")
            : Path.GetFullPath(existingDataDirectory!);
        var effectiveInstanceId = string.IsNullOrWhiteSpace(instanceId)
            ? $"e2e_{Guid.NewGuid():N}"
            : instanceId;
        var exePath = LocateNetClipExecutable();

        return new NetClipAppSession(dataDir, effectiveInstanceId, exePath, ownsDir, testName ?? "E2ETest");
    }

    /// <summary>
    /// Captures a desktop screenshot, UIA window summary, and NetClip application log tail
    /// into <c>TestResults/e2e-diagnostics/</c> from the active session (if any).
    /// </summary>
    public static string? TryCaptureActiveDiagnostics(string reason)
        => ActiveSession.Value?.CaptureDiagnostics(reason);

    /// <summary>
    /// Creates a baseline isolated AppSettings suitable for deterministic E2E runs
    /// (onboarding skipped, auto-update network check off, LAN sync off, global hotkeys disabled).
    /// </summary>
    public static AppSettings CreateIsolatedWorkbenchSettings(
        AppLanguage language = AppLanguage.EnUs,
        bool hasCompletedOnboarding = true)
    {
        return new AppSettings
        {
            HasCompletedOnboarding = hasCompletedOnboarding,
            Language = language,
            LaunchAtStartup = false,
            StartMinimizedToTray = false,
            AutoCheckUpdatesOnStartup = false,
            LanSyncEnabled = false,
            UrlPreviewFetchMode = UrlPreviewFetchMode.Disabled,
            HotkeyModifiers = HotkeyModifiers.None,
            HotkeyKey = string.Empty,
            WorkbenchHotkeyModifiers = HotkeyModifiers.None,
            WorkbenchHotkeyKey = string.Empty,
            PlainTextPasteHotkeyModifiers = HotkeyModifiers.None,
            PlainTextPasteHotkeyKey = string.Empty,
            PauseCaptureHotkeyModifiers = HotkeyModifiers.None,
            PauseCaptureHotkeyKey = string.Empty
        };
    }

    public async Task SeedDatabaseAsync(
        AppSettings? settings = null,
        IEnumerable<ClipboardEntry>? entries = null,
        IEnumerable<string>? groupNames = null)
    {
        var factory = new SqliteConnectionFactory(DatabasePath, pooling: false);
        var clipRepo = new SqliteClipboardRepository(factory);
        await clipRepo.InitializeAsync();

        var settingsRepo = new SqliteSettingsRepository(factory);

        if (settings is not null)
        {
            await settingsRepo.SaveAsync(settings);
        }

        if (groupNames is not null)
        {
            foreach (var groupName in groupNames)
            {
                await clipRepo.CreateGroupAsync(groupName, string.Empty, "folder", "secondary");
            }
        }

        if (entries is not null)
        {
            foreach (var entry in entries)
            {
                await clipRepo.UpsertAsync(entry);
            }
        }

        SqliteConnection.ClearAllPools();
    }

    public async Task<AppSettings> ReadSettingsAsync()
    {
        var factory = new SqliteConnectionFactory(DatabasePath, pooling: false);
        var clipRepo = new SqliteClipboardRepository(factory);
        await clipRepo.InitializeAsync();
        var repo = new SqliteSettingsRepository(factory);
        var settings = await repo.LoadAsync();
        SqliteConnection.ClearAllPools();
        return settings;
    }

    public async Task<IReadOnlyList<ClipboardEntry>> ReadEntriesAsync(int limit = 100)
    {
        var factory = new SqliteConnectionFactory(DatabasePath, pooling: false);
        var repo = new SqliteClipboardRepository(factory);
        await repo.InitializeAsync();
        var entries = await repo.QueryAsync(new ClipboardQuery { Limit = limit });
        SqliteConnection.ClearAllPools();
        return entries;
    }

    public async Task<IReadOnlyList<ClipGroup>> ReadGroupsAsync()
    {
        var factory = new SqliteConnectionFactory(DatabasePath, pooling: false);
        var repo = new SqliteClipboardRepository(factory);
        await repo.InitializeAsync();
        var groups = await repo.GetGroupsAsync();
        SqliteConnection.ClearAllPools();
        return groups;
    }

    public void Launch(params string[] extraArgs)
    {
        if (Application is not null)
        {
            throw new InvalidOperationException("Application is already launched for this session.");
        }

        var psi = BuildStartInfo(extraArgs);
        Application = Application.Launch(psi);
    }

    /// <summary>
    /// Spawns a secondary <c>NetClip.exe</c> process targeting the exact same <c>--data-dir</c>
    /// and <c>--instance-id</c>, waiting for it to signal the primary instance and exit.
    /// </summary>
    public int LaunchSecondaryInstanceAndWaitForExit(TimeSpan? timeout = null, params string[] extraArgs)
    {
        var psi = BuildStartInfo(extraArgs);
        using var secondary = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start secondary NetClip.exe process.");

        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(10);
        if (!secondary.WaitForExit((int)effectiveTimeout.TotalMilliseconds))
        {
            var diagNote = CaptureDiagnostics("SecondaryInstanceTimeout");
            try { secondary.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException(
                $"Secondary NetClip instance (PID={secondary.Id}) did not exit within {effectiveTimeout.TotalSeconds:F1}s. {diagNote}");
        }

        return secondary.ExitCode;
    }

    public void StopProcess()
    {
        if (Application is null)
        {
            return;
        }

        try
        {
            if (!Application.HasExited)
            {
                Application.Kill();
                using var proc = Process.GetProcessById(Application.ProcessId);
                proc.WaitForExit(5000);
            }
        }
        catch
        {
        }
        finally
        {
            try { Application.Dispose(); } catch { }
            Application = null;
            SqliteConnection.ClearAllPools();
        }
    }

    public Window WaitForWindowByAutomationId(string automationId, TimeSpan? timeout = null)
    {
        var app = Application ?? throw new InvalidOperationException("Call Launch() before waiting for windows.");
        var effectiveTimeout = timeout ?? DefaultLaunchTimeout;

        var result = Retry.WhileNull(
            () => FindWindowByAutomationId(app, automationId),
            timeout: effectiveTimeout,
            interval: TimeSpan.FromMilliseconds(120));

        if (result.Result is null)
        {
            var diagNote = CaptureDiagnostics($"WaitForWindow_{automationId}");
            throw new TimeoutException(
                $"Timed out after {effectiveTimeout.TotalSeconds:F1}s waiting for window AutomationId='{automationId}'. " +
                $"HasExited={app.HasExited}. {diagNote}\nActive UIA windows:\n{DumpActiveWindows()}");
        }

        return result.Result;
    }

    public bool WaitForWindowClosed(string automationId, TimeSpan? timeout = null)
    {
        var app = Application ?? throw new InvalidOperationException("Call Launch() before waiting for windows.");
        var result = Retry.WhileNotNull(
            () => FindWindowByAutomationId(app, automationId),
            timeout: timeout ?? DefaultWindowTimeout,
            interval: TimeSpan.FromMilliseconds(100));

        if (!result.Success)
        {
            CaptureDiagnostics($"WindowDidNotClose_{automationId}");
        }

        return result.Success;
    }

    /// <summary>
    /// Saves a desktop screenshot (PNG) plus a text bundle containing process state,
    /// active UIA windows, and recent application log tails into <c>TestResults/e2e-diagnostics/</c>.
    /// </summary>
    public string CaptureDiagnostics(string reason)
    {
        try
        {
            var diagDir = Path.Combine(LocateRepoRoot(), "TestResults", "e2e-diagnostics");
            Directory.CreateDirectory(diagDir);

            var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmssfff");
            var prefix = $"{stamp}_{SanitizeFileToken(TestName)}_{SanitizeFileToken(reason)}";
            var pngPath = Path.Combine(diagDir, prefix + ".png");
            var logPath = Path.Combine(diagDir, prefix + ".txt");

            var screenshotStatus = "skipped";
            try
            {
                using var screenshot = Capture.Screen();
                screenshot.ToFile(pngPath);
                screenshotStatus = pngPath;
            }
            catch (Exception ex)
            {
                screenshotStatus = $"failed ({ex.GetType().Name}: {ex.Message})";
            }

            var sb = new StringBuilder();
            sb.AppendLine($"TimestampUtc: {DateTimeOffset.UtcNow:O}");
            sb.AppendLine($"TestName:     {TestName}");
            sb.AppendLine($"Reason:       {reason}");
            sb.AppendLine($"InstanceId:   {InstanceId}");
            sb.AppendLine($"Executable:   {ExecutablePath}");
            sb.AppendLine($"DataDir:      {DataDirectory}");
            sb.AppendLine($"Screenshot:   {screenshotStatus}");

            if (Application is not null)
            {
                try
                {
                    var exited = Application.HasExited;
                    sb.AppendLine($"Process:      PID={Application.ProcessId}, HasExited={exited}" +
                                  (exited ? $", ExitCode={Application.ExitCode}" : string.Empty));
                }
                catch (Exception ex)
                {
                    sb.AppendLine($"Process:      <unavailable: {ex.Message}>");
                }
            }
            else
            {
                sb.AppendLine("Process:      (not launched)");
            }

            sb.AppendLine();
            sb.AppendLine("=== Active UIA Windows ===");
            sb.AppendLine(DumpActiveWindows());

            sb.AppendLine("=== Application Logs Tail ===");
            AppendAppLogsTail(sb, LogsDirectory);

            File.WriteAllText(logPath, sb.ToString(), Encoding.UTF8);
            return $"Diagnostics saved: {logPath} (screenshot: {screenshotStatus})";
        }
        catch (Exception ex)
        {
            return $"(diagnostics capture failed: {ex.Message})";
        }
    }

    private static void AppendAppLogsTail(StringBuilder sb, string logsDir)
    {
        if (!Directory.Exists(logsDir))
        {
            sb.AppendLine("(logs directory does not exist)");
            return;
        }

        var logFiles = Directory.EnumerateFiles(logsDir, "*.*", SearchOption.TopDirectoryOnly)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Take(4)
            .ToList();

        if (logFiles.Count == 0)
        {
            sb.AppendLine("(no log files present)");
            return;
        }

        const int maxTailChars = 24 * 1024;
        foreach (var file in logFiles)
        {
            sb.AppendLine($"--- {Path.GetFileName(file)} ---");
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                var text = reader.ReadToEnd();
                if (text.Length > maxTailChars)
                {
                    sb.AppendLine($"...(truncated {text.Length - maxTailChars} chars)...");
                    sb.AppendLine(text[^maxTailChars..]);
                }
                else
                {
                    sb.AppendLine(text);
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine($"<failed to read log: {ex.Message}>");
            }
        }
    }

    private static string SanitizeFileToken(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "diag";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(Math.Min(raw.Length, 64));
        foreach (var ch in raw)
        {
            if (sb.Length >= 64)
            {
                break;
            }

            sb.Append(invalid.Contains(ch) || char.IsWhiteSpace(ch) ? '_' : ch);
        }

        return sb.ToString();
    }

    public string DumpActiveWindows()
    {
        if (Application is null)
        {
            return "(not launched)";
        }

        try
        {
            if (Application.HasExited)
            {
                return $"(process exited with code {Application.ExitCode})";
            }

            var sb = new StringBuilder();
            var windows = Application.GetAllTopLevelWindows(Automation);
            if (windows.Length == 0)
            {
                return "(0 top-level windows)";
            }

            foreach (var win in windows)
            {
                AppendWindowSummary(sb, win, indent: 0);
                try
                {
                    foreach (var modal in win.ModalWindows)
                    {
                        AppendWindowSummary(sb, modal, indent: 2);
                    }
                }
                catch
                {
                }
            }

            return sb.ToString();
        }
        catch (Exception ex)
        {
            return $"(failed to inspect windows: {ex.Message})";
        }
    }

    private Window? FindWindowByAutomationId(Application app, string automationId)
    {
        if (app.HasExited)
        {
            return null;
        }

        try
        {
            var topWindows = app.GetAllTopLevelWindows(Automation);
            foreach (var win in topWindows)
            {
                if (MatchesWindow(win, automationId))
                {
                    return win;
                }

                // Check modal child windows (e.g., ClipEditorDialog owned by MainWindow)
                try
                {
                    foreach (var modal in win.ModalWindows)
                    {
                        if (MatchesWindow(modal, automationId))
                        {
                            return modal;
                        }
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static bool MatchesWindow(Window window, string automationId)
    {
        try
        {
            if (window.Properties.IsOffscreen.TryGetValue(out var isOffscreen) && isOffscreen)
            {
                return false;
            }

            var winId = window.Properties.AutomationId.ValueOrDefault;
            if (string.Equals(winId, automationId, StringComparison.Ordinal))
            {
                return true;
            }

            // Fallback: Avalonia sometimes exposes AutomationId on the root content element
            var childMatch = window.FindFirstChild(cf => cf.ByAutomationId(automationId));
            return childMatch is not null;
        }
        catch
        {
            return false;
        }
    }

    private static void AppendWindowSummary(StringBuilder sb, Window win, int indent)
    {
        var pad = new string(' ', indent);
        try
        {
            var id = win.Properties.AutomationId.ValueOrDefault ?? "";
            var title = win.Title ?? "";
            var offscreen = win.Properties.IsOffscreen.ValueOrDefault;
            sb.AppendLine($"{pad}- Window Id='{id}', Title='{title}', Offscreen={offscreen}");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"{pad}- Window <error: {ex.Message}>");
        }
    }

    private ProcessStartInfo BuildStartInfo(string[] extraArgs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ExecutablePath,
            WorkingDirectory = Path.GetDirectoryName(ExecutablePath) ?? Environment.CurrentDirectory,
            UseShellExecute = false
        };

        psi.ArgumentList.Add("--data-dir");
        psi.ArgumentList.Add(DataDirectory);
        psi.ArgumentList.Add("--instance-id");
        psi.ArgumentList.Add(InstanceId);

        foreach (var arg in extraArgs)
        {
            if (!string.IsNullOrWhiteSpace(arg))
            {
                psi.ArgumentList.Add(arg);
            }
        }

        return psi;
    }

    private static string LocateNetClipExecutable()
    {
        // Prefer the sibling build matching the test project's Configuration (Debug or Release)
        var config = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
            ? "Release"
            : "Debug";

        var repoRoot = LocateRepoRoot();
        var primaryCandidate = Path.Combine(repoRoot, "src", "NetClip.App", "bin", config, "net10.0", "NetClip.exe");
        if (File.Exists(primaryCandidate))
        {
            return primaryCandidate;
        }

        var localCandidate = Path.Combine(AppContext.BaseDirectory, "NetClip.exe");
        if (File.Exists(localCandidate))
        {
            return localCandidate;
        }

        var fallbackConfig = config == "Release" ? "Debug" : "Release";
        var fallbackCandidate = Path.Combine(repoRoot, "src", "NetClip.App", "bin", fallbackConfig, "net10.0", "NetClip.exe");
        if (File.Exists(fallbackCandidate))
        {
            return fallbackCandidate;
        }

        throw new FileNotFoundException(
            $"Could not locate NetClip.exe. Build NetClip.App before running E2E tests. Checked '{primaryCandidate}'.");
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetClip.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate NetClip.sln from E2E test output directory.");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (ReferenceEquals(ActiveSession.Value, this))
        {
            ActiveSession.Value = _previousSession;
        }

        StopProcess();
        try { Automation.Dispose(); } catch { }

        if (_ownsDataDirectory)
        {
            TryDeleteDirectoryWithRetry(DataDirectory);
        }
    }

    private static void TryDeleteDirectoryWithRetry(string path)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (!Directory.Exists(path))
                {
                    return;
                }

                Directory.Delete(path, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(150);
            }
        }
    }
}
