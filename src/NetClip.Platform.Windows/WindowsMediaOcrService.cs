using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Platform.Windows.Logging;

namespace NetClip.Platform.Windows;

/// <summary>
/// Offline Windows 10/11 OCR provider backed by the built-in WinRT Windows.Media.Ocr.OcrEngine
/// (supports Chinese Simplified, English, and all installed Windows OCR language packs with zero external dependencies).
/// </summary>
public sealed class WindowsMediaOcrService : IOcrService
{
    private static readonly TimeSpan OcrTimeout = TimeSpan.FromSeconds(12);

    private const string WinRtOcrScript = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        $imgPath = $env:NETCLIP_OCR_IMAGE_PATH
        if ([string]::IsNullOrWhiteSpace($imgPath) -or -not (Test-Path -LiteralPath $imgPath)) { exit 2 }

        Add-Type -AssemblyName System.Runtime.WindowsRuntime
        $null = [Windows.Storage.StorageFile, Windows.Storage, ContentType=WindowsRuntime]
        $null = [Windows.Storage.FileAccessMode, Windows.Storage, ContentType=WindowsRuntime]
        $null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
        $null = [Windows.Graphics.Imaging.SoftwareBitmap, Windows.Graphics.Imaging, ContentType=WindowsRuntime]
        $null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType=WindowsRuntime]
        $null = [Windows.Media.Ocr.OcrResult, Windows.Foundation, ContentType=WindowsRuntime]

        $asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
            $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
        })[0]

        function Await-WinRT($op, $resultType) {
            $netTask = $asTaskGeneric.MakeGenericMethod($resultType).Invoke($null, @($op))
            $netTask.Wait() | Out-Null
            return $netTask.Result
        }

        $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
        if ($null -eq $engine) {
            $langs = [Windows.Media.Ocr.OcrEngine]::AvailableRecognizerLanguages
            if ($langs.Count -eq 0) { exit 3 }
            $engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage($langs[0])
        }
        if ($null -eq $engine) { exit 3 }

        $file = Await-WinRT ([Windows.Storage.StorageFile]::GetFileFromPathAsync($imgPath)) ([Windows.Storage.StorageFile])
        $stream = Await-WinRT ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
        $bitmap = $null
        try {
            $decoder = Await-WinRT ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
            $bitmap = Await-WinRT ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
            $ocrResult = Await-WinRT ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
            foreach ($line in $ocrResult.Lines) {
                [Console]::WriteLine($line.Text)
            }
        }
        finally {
            if ($null -ne $bitmap) { $bitmap.Dispose() }
            if ($null -ne $stream) { $stream.Dispose() }
        }
        """;

    private readonly ILogger<WindowsMediaOcrService> _logger;
    private readonly TimeSpan _timeout;
    private readonly bool? _isConfiguredOverride;
    private readonly Func<ProcessStartInfo, CancellationToken, Task<(bool Started, int ExitCode, string Stdout, string Stderr)>> _processRunner;

    public WindowsMediaOcrService(ILogger<WindowsMediaOcrService>? logger = null)
        : this(OcrTimeout, RunProcessAsync, isConfiguredOverride: null, logger)
    {
    }

    internal WindowsMediaOcrService(
        TimeSpan timeout,
        Func<ProcessStartInfo, CancellationToken, Task<(bool Started, int ExitCode, string Stdout, string Stderr)>> processRunner,
        bool? isConfiguredOverride = true,
        ILogger<WindowsMediaOcrService>? logger = null)
    {
        _timeout = timeout;
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _isConfiguredOverride = isConfiguredOverride;
        _logger = logger ?? NullLogger<WindowsMediaOcrService>.Instance;
    }

    public string ProviderName => Loc.T(LKeys.Windows_Ocr_ProviderName);
    public bool IsConfigured => _isConfiguredOverride ?? OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763);

    public async Task<OcrExtractionResult> RecognizeAsync(byte[] imageBytes, CancellationToken ct = default)
    {
        if (!IsConfigured)
        {
            return new OcrExtractionResult(
                IsConfigured: false,
                Succeeded: false,
                ExtractedText: string.Empty,
                LineCount: 0,
                ProviderName: ProviderName,
                NoticeMessage: Loc.T(LKeys.Windows_Ocr_OsUnsupported));
        }

        if (imageBytes is null || imageBytes.Length == 0)
        {
            return new OcrExtractionResult(
                IsConfigured: true,
                Succeeded: false,
                ExtractedText: string.Empty,
                LineCount: 0,
                ProviderName: ProviderName,
                NoticeMessage: Loc.T(LKeys.Infra_Ocr_EmptyImage));
        }

        var sw = Stopwatch.GetTimestamp();
        var tempFile = Path.Combine(Path.GetTempPath(), $"netclip_ocr_{Guid.NewGuid():N}.png");
        try
        {
            await File.WriteAllBytesAsync(tempFile, imageBytes, ct).ConfigureAwait(false);

            var encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(WinRtOcrScript));
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encodedScript}",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.Environment["NETCLIP_OCR_IMAGE_PATH"] = tempFile;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_timeout);

            var (started, exitCode, rawStdout, rawStderr) = await _processRunner(psi, timeoutCts.Token).ConfigureAwait(false);
            if (!started)
            {
                return new OcrExtractionResult(true, false, string.Empty, 0, ProviderName, Loc.T(LKeys.Windows_Ocr_ProcessStartFailed));
            }

            var stdout = rawStdout.Trim();
            var stderr = rawStderr.Trim();

            if (exitCode == 3)
            {
                _logger.WindowsOcrFailed(exitCode, Stopwatch.GetElapsedTime(sw).TotalMilliseconds, "no_ocr_language_pack_installed");
                return new OcrExtractionResult(
                    IsConfigured: false,
                    Succeeded: false,
                    ExtractedText: string.Empty,
                    LineCount: 0,
                    ProviderName: ProviderName,
                    NoticeMessage: Loc.T(LKeys.Windows_Ocr_NoLanguagePack));
            }

            if (exitCode != 0)
            {
                _logger.WindowsOcrFailed(exitCode, Stopwatch.GetElapsedTime(sw).TotalMilliseconds, stderr.Length > 200 ? stderr[..200] : stderr);
                return new OcrExtractionResult(true, false, string.Empty, 0, ProviderName, Loc.T(LKeys.Windows_Ocr_RecognitionFailed));
            }

            if (string.IsNullOrWhiteSpace(stdout))
            {
                _logger.WindowsOcrCompleted(imageBytes.Length, 0, 0, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
                return new OcrExtractionResult(true, true, string.Empty, 0, ProviderName, Loc.T(LKeys.Infra_Ocr_NoTextDetected));
            }

            var lines = stdout.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var joined = string.Join(Environment.NewLine, lines);
            _logger.WindowsOcrCompleted(imageBytes.Length, lines.Length, joined.Length, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            return new OcrExtractionResult(
                IsConfigured: true,
                Succeeded: true,
                ExtractedText: joined,
                LineCount: lines.Length,
                ProviderName: ProviderName);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.WindowsOcrTimedOut(_timeout.TotalSeconds, imageBytes.Length);
            return new OcrExtractionResult(true, false, string.Empty, 0, ProviderName, Loc.T(LKeys.Windows_Ocr_Timeout));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.WindowsOcrException(ex, Stopwatch.GetElapsedTime(sw).TotalMilliseconds);
            return new OcrExtractionResult(true, false, string.Empty, 0, ProviderName, Loc.F(LKeys.Windows_Ocr_Exception, ex.Message));
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    internal static async Task<(bool Started, int ExitCode, string Stdout, string Stderr)> RunProcessAsync(
        ProcessStartInfo psi,
        CancellationToken ct)
    {
        using var proc = new Process { StartInfo = psi };
        if (!proc.Start())
        {
            return (false, -1, string.Empty, string.Empty);
        }

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);

        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            return (true, proc.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }
    }
}
