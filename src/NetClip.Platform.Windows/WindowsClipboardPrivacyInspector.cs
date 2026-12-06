using System.Buffers.Binary;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Platform.Windows.Logging;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

/// <summary>
/// Inspects Windows standard privacy clipboard formats written by password managers
/// (1Password, Bitwarden, KeePass, Windows Hello, Chromium/Edge password autofill)
/// to ensure sensitive secrets are never captured or persisted to disk.
/// </summary>
public sealed class WindowsClipboardPrivacyInspector : IClipboardPrivacyInspector
{
    public const string ExcludeFromMonitorFormatName = "ExcludeClipboardContentFromMonitorProcessing";
    public const string CanIncludeInHistoryFormatName = "CanIncludeInClipboardHistory";
    public const string ClipboardViewerIgnoreFormatName = "Clipboard Viewer Ignore";

    private readonly IWindowsPrivacyNative _native;
    private readonly ILogger<WindowsClipboardPrivacyInspector> _logger;
    private readonly uint _excludeFromMonitorFormat;
    private readonly uint _canIncludeInHistoryFormat;
    private readonly uint _clipboardViewerIgnoreFormat;

    public WindowsClipboardPrivacyInspector(ILogger<WindowsClipboardPrivacyInspector>? logger = null)
        : this(Win32PrivacyNative.Instance, logger)
    {
    }

    internal WindowsClipboardPrivacyInspector(
        IWindowsPrivacyNative native,
        ILogger<WindowsClipboardPrivacyInspector>? logger = null)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _logger = logger ?? NullLogger<WindowsClipboardPrivacyInspector>.Instance;
        if (_native.IsWindows)
        {
            _excludeFromMonitorFormat = _native.RegisterClipboardFormat(ExcludeFromMonitorFormatName);
            _canIncludeInHistoryFormat = _native.RegisterClipboardFormat(CanIncludeInHistoryFormatName);
            _clipboardViewerIgnoreFormat = _native.RegisterClipboardFormat(ClipboardViewerIgnoreFormatName);
        }
    }

    public bool ShouldIgnoreCurrentClipboard(out string? reason)
    {
        reason = null;
        if (!_native.IsWindows)
        {
            return false;
        }

        if (_excludeFromMonitorFormat != 0 && _native.IsClipboardFormatAvailable(_excludeFromMonitorFormat))
        {
            reason = ExcludeFromMonitorFormatName;
            _logger.PrivacyInspectorBlocked(reason);
            return true;
        }

        if (_clipboardViewerIgnoreFormat != 0 && _native.IsClipboardFormatAvailable(_clipboardViewerIgnoreFormat))
        {
            reason = ClipboardViewerIgnoreFormatName;
            _logger.PrivacyInspectorBlocked(reason);
            return true;
        }

        if (_canIncludeInHistoryFormat != 0 && _native.IsClipboardFormatAvailable(_canIncludeInHistoryFormat))
        {
            if (IsCanIncludeInHistoryZero())
            {
                reason = $"{CanIncludeInHistoryFormatName}=0";
                _logger.PrivacyInspectorBlocked(reason);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Evaluates the raw payload bytes of the Windows <c>CanIncludeInClipboardHistory</c> format.
    /// Per Microsoft Clipboard History spec, a 4-byte DWORD value of 0 prohibits recording.
    /// Returns true if capture should be blocked (fail-closed on empty/zero payloads).
    /// </summary>
    public static bool IsCanIncludeInHistoryBlocked(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return true;
        }

        if (data.Length >= 4)
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(data) == 0;
        }

        foreach (var b in data)
        {
            if (b != 0)
            {
                return false;
            }
        }

        return true;
    }

    private bool IsCanIncludeInHistoryZero()
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (_native.OpenClipboard(0))
            {
                try
                {
                    if (!_native.TryReadClipboardBytes(_canIncludeInHistoryFormat, 16, out var buffer))
                    {
                        // Format was advertised as available but payload could not be read; fail closed.
                        return true;
                    }

                    return IsCanIncludeInHistoryBlocked(buffer);
                }
                finally
                {
                    _native.CloseClipboard();
                }
            }

            _native.Sleep(15 * (attempt + 1));
        }

        // Format is present on the clipboard, and we couldn't inspect it due to transient lock:
        // fail closed so sensitive data is never persisted.
        _logger.PrivacyInspectorOpenFailedFailClosed(4);
        return true;
    }
}
