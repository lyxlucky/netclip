using System.Buffers.Binary;
using System.Runtime.InteropServices;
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

    private readonly ILogger<WindowsClipboardPrivacyInspector> _logger;
    private readonly uint _excludeFromMonitorFormat;
    private readonly uint _canIncludeInHistoryFormat;
    private readonly uint _clipboardViewerIgnoreFormat;

    public WindowsClipboardPrivacyInspector(ILogger<WindowsClipboardPrivacyInspector>? logger = null)
    {
        _logger = logger ?? NullLogger<WindowsClipboardPrivacyInspector>.Instance;
        if (OperatingSystem.IsWindows())
        {
            _excludeFromMonitorFormat = Win32Api.RegisterClipboardFormatW(ExcludeFromMonitorFormatName);
            _canIncludeInHistoryFormat = Win32Api.RegisterClipboardFormatW(CanIncludeInHistoryFormatName);
            _clipboardViewerIgnoreFormat = Win32Api.RegisterClipboardFormatW(ClipboardViewerIgnoreFormatName);
        }
    }

    public bool ShouldIgnoreCurrentClipboard(out string? reason)
    {
        reason = null;
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (_excludeFromMonitorFormat != 0 && Win32Api.IsClipboardFormatAvailable(_excludeFromMonitorFormat))
        {
            reason = ExcludeFromMonitorFormatName;
            _logger.PrivacyInspectorBlocked(reason);
            return true;
        }

        if (_clipboardViewerIgnoreFormat != 0 && Win32Api.IsClipboardFormatAvailable(_clipboardViewerIgnoreFormat))
        {
            reason = ClipboardViewerIgnoreFormatName;
            _logger.PrivacyInspectorBlocked(reason);
            return true;
        }

        if (_canIncludeInHistoryFormat != 0 && Win32Api.IsClipboardFormatAvailable(_canIncludeInHistoryFormat))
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
            if (Win32Api.OpenClipboard(0))
            {
                try
                {
                    var handle = Win32Api.GetClipboardData(_canIncludeInHistoryFormat);
                    if (handle == 0)
                    {
                        // Format was advertised as available but payload handle is null; fail closed.
                        return true;
                    }

                    var size = (int)Math.Min((ulong)Win32Api.GlobalSize(handle), 16UL);
                    if (size <= 0)
                    {
                        return true;
                    }

                    var ptr = Win32Api.GlobalLock(handle);
                    if (ptr == 0)
                    {
                        return true;
                    }

                    try
                    {
                        Span<byte> buffer = stackalloc byte[size];
                        for (var i = 0; i < size; i++)
                        {
                            buffer[i] = Marshal.ReadByte(ptr, i);
                        }

                        return IsCanIncludeInHistoryBlocked(buffer);
                    }
                    finally
                    {
                        Win32Api.GlobalUnlock(handle);
                    }
                }
                finally
                {
                    Win32Api.CloseClipboard();
                }
            }

            Thread.Sleep(15 * (attempt + 1));
        }

        // Format is present on the clipboard, and we couldn't inspect it due to transient lock:
        // fail closed so sensitive data is never persisted.
        _logger.PrivacyInspectorOpenFailedFailClosed(4);
        return true;
    }
}
