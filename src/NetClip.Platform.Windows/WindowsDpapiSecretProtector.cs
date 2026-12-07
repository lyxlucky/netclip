using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetClip.Core.Abstractions;
using NetClip.Platform.Windows.Logging;
using NetClip.Platform.Windows.Native;

namespace NetClip.Platform.Windows;

/// <summary>
/// Protects secrets at rest using Windows DPAPI (CurrentUser scope) via crypt32.dll.
/// Stored format: "dpapi:v1:&lt;base64&gt;". Legacy plaintext values are returned as-is on Unprotect
/// so existing databases migrate seamlessly on next save.
/// Fail-closed on Protect failures (never silently degrades to plaintext) and zeroes unmanaged buffers before freeing.
/// </summary>
public sealed class WindowsDpapiSecretProtector : ISecretProtector
{
    private const string Prefix = "dpapi:v1:";
    private const uint CryptProtectUiForbidden = 0x01;
    private static readonly byte[] EntropyBytes = Encoding.UTF8.GetBytes("NetClip.SecretProtector.v1");

    private readonly IWindowsDpapiNative _native;
    private readonly ILogger<WindowsDpapiSecretProtector> _logger;

    public WindowsDpapiSecretProtector(ILogger<WindowsDpapiSecretProtector>? logger = null)
        : this(Win32DpapiNative.Instance, logger)
    {
    }

    internal WindowsDpapiSecretProtector(
        IWindowsDpapiNative native,
        ILogger<WindowsDpapiSecretProtector>? logger = null)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _logger = logger ?? NullLogger<WindowsDpapiSecretProtector>.Instance;
    }

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return string.Empty;
        }

        if (plaintext.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return plaintext;
        }

        if (!_native.IsWindows)
        {
            throw new PlatformNotSupportedException("Windows DPAPI secret protection requires Windows.");
        }

        var inputBytes = Encoding.UTF8.GetBytes(plaintext);
        var inPtr = IntPtr.Zero;
        var entropyPtr = IntPtr.Zero;
        var outBlob = new DpapiDataBlob();
        try
        {
            inPtr = Marshal.AllocHGlobal(inputBytes.Length);
            Marshal.Copy(inputBytes, 0, inPtr, inputBytes.Length);
            var inBlob = new DpapiDataBlob { cbData = inputBytes.Length, pbData = inPtr };

            entropyPtr = Marshal.AllocHGlobal(EntropyBytes.Length);
            Marshal.Copy(EntropyBytes, 0, entropyPtr, EntropyBytes.Length);
            var entropyBlob = new DpapiDataBlob { cbData = EntropyBytes.Length, pbData = entropyPtr };

            if (!_native.CryptProtectData(
                    ref inBlob,
                    ref entropyBlob,
                    CryptProtectUiForbidden,
                    out outBlob,
                    out var win32Error))
            {
                _logger.DpapiProtectFailed(win32Error);
                throw new CryptographicException($"Windows DPAPI CryptProtectData failed with Win32 error {win32Error}.");
            }

            if (outBlob.cbData <= 0 || outBlob.pbData == IntPtr.Zero)
            {
                _logger.DpapiProtectEmptyBuffer();
                throw new CryptographicException("Windows DPAPI CryptProtectData returned an empty buffer.");
            }

            var protectedBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, protectedBytes, 0, outBlob.cbData);
            return Prefix + Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inputBytes);
            if (inPtr != IntPtr.Zero)
            {
                ZeroUnmanagedBuffer(inPtr, inputBytes.Length);
                Marshal.FreeHGlobal(inPtr);
            }

            if (entropyPtr != IntPtr.Zero)
            {
                ZeroUnmanagedBuffer(entropyPtr, EntropyBytes.Length);
                Marshal.FreeHGlobal(entropyPtr);
            }

            if (outBlob.pbData != IntPtr.Zero)
            {
                _native.LocalFree(outBlob.pbData);
            }
        }
    }

    public string Unprotect(string storedValue)
    {
        if (string.IsNullOrEmpty(storedValue))
        {
            return string.Empty;
        }

        if (!storedValue.StartsWith(Prefix, StringComparison.Ordinal))
        {
            // Legacy plaintext value (migrated to DPAPI on next Save)
            return storedValue;
        }

        if (!_native.IsWindows)
        {
            return string.Empty;
        }

        byte[] protectedBytes;
        try
        {
            protectedBytes = Convert.FromBase64String(storedValue[Prefix.Length..]);
        }
        catch (FormatException)
        {
            _logger.DpapiInvalidBase64();
            return string.Empty;
        }

        if (protectedBytes.Length == 0)
        {
            return string.Empty;
        }

        var inPtr = IntPtr.Zero;
        var entropyPtr = IntPtr.Zero;
        var outBlob = new DpapiDataBlob();
        try
        {
            inPtr = Marshal.AllocHGlobal(protectedBytes.Length);
            Marshal.Copy(protectedBytes, 0, inPtr, protectedBytes.Length);
            var inBlob = new DpapiDataBlob { cbData = protectedBytes.Length, pbData = inPtr };

            entropyPtr = Marshal.AllocHGlobal(EntropyBytes.Length);
            Marshal.Copy(EntropyBytes, 0, entropyPtr, EntropyBytes.Length);
            var entropyBlob = new DpapiDataBlob { cbData = EntropyBytes.Length, pbData = entropyPtr };

            if (!_native.CryptUnprotectData(
                    ref inBlob,
                    ref entropyBlob,
                    CryptProtectUiForbidden,
                    out outBlob,
                    out var win32Error))
            {
                _logger.DpapiUnprotectFailed(win32Error);
                return string.Empty;
            }

            if (outBlob.cbData <= 0 || outBlob.pbData == IntPtr.Zero)
            {
                return string.Empty;
            }

            var plainBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);
            try
            {
                return Encoding.UTF8.GetString(plainBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }
        finally
        {
            if (inPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(inPtr);
            }

            if (entropyPtr != IntPtr.Zero)
            {
                ZeroUnmanagedBuffer(entropyPtr, EntropyBytes.Length);
                Marshal.FreeHGlobal(entropyPtr);
            }

            if (outBlob.pbData != IntPtr.Zero)
            {
                if (outBlob.cbData > 0)
                {
                    ZeroUnmanagedBuffer(outBlob.pbData, outBlob.cbData);
                }

                _native.LocalFree(outBlob.pbData);
            }
        }
    }

    internal static void ZeroUnmanagedBuffer(IntPtr ptr, int length)
    {
        if (ptr == IntPtr.Zero || length <= 0)
        {
            return;
        }

        // Overwrite unmanaged buffer in bounded chunks without large allocations
        var chunkSize = Math.Min(length, 256);
        var zeros = new byte[chunkSize];
        var remaining = length;
        var offset = 0;
        while (remaining > 0)
        {
            var count = Math.Min(remaining, chunkSize);
            Marshal.Copy(zeros, 0, ptr + offset, count);
            offset += count;
            remaining -= count;
        }
    }
}
