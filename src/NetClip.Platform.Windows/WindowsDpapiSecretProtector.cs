using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using NetClip.Core.Abstractions;

namespace NetClip.Platform.Windows;

/// <summary>
/// Protects secrets at rest using Windows DPAPI (CurrentUser scope) via crypt32.dll.
/// Stored format: "dpapi:v1:&lt;base64&gt;". Legacy plaintext values are returned as-is on Unprotect
/// so existing databases migrate seamlessly on next save.
/// Fail-closed on Protect failures (never silently degrades to plaintext) and zeroes unmanaged buffers before freeing.
/// </summary>
public sealed class WindowsDpapiSecretProtector : ISecretProtector
{
    private const string LogCategory = nameof(WindowsDpapiSecretProtector);
    private const string Prefix = "dpapi:v1:";
    private const uint CryptProtectUiForbidden = 0x01;
    private static readonly byte[] EntropyBytes = Encoding.UTF8.GetBytes("NetClip.SecretProtector.v1");

    private readonly IAppLogger _logger;

    public WindowsDpapiSecretProtector(IAppLogger? logger = null)
    {
        _logger = logger ?? NullAppLogger.Instance;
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

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Windows DPAPI secret protection requires Windows.");
        }

        var inputBytes = Encoding.UTF8.GetBytes(plaintext);
        var inPtr = IntPtr.Zero;
        var entropyPtr = IntPtr.Zero;
        var outBlob = new DataBlob();
        try
        {
            inPtr = Marshal.AllocHGlobal(inputBytes.Length);
            Marshal.Copy(inputBytes, 0, inPtr, inputBytes.Length);
            var inBlob = new DataBlob { cbData = inputBytes.Length, pbData = inPtr };

            entropyPtr = Marshal.AllocHGlobal(EntropyBytes.Length);
            Marshal.Copy(EntropyBytes, 0, entropyPtr, EntropyBytes.Length);
            var entropyBlob = new DataBlob { cbData = EntropyBytes.Length, pbData = entropyPtr };

            if (!CryptProtectData(
                    ref inBlob,
                    null,
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out outBlob))
            {
                var win32Error = Marshal.GetLastWin32Error();
                _logger.LogError(LogCategory, $"Windows DPAPI CryptProtectData failed (Win32 error {win32Error}). Refusing to persist plaintext secret.");
                throw new CryptographicException($"Windows DPAPI CryptProtectData failed with Win32 error {win32Error}.");
            }

            if (outBlob.cbData <= 0 || outBlob.pbData == IntPtr.Zero)
            {
                _logger.LogError(LogCategory, "Windows DPAPI CryptProtectData returned an empty buffer.");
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
                LocalFree(outBlob.pbData);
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

        if (!OperatingSystem.IsWindows())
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
            _logger.LogWarning(LogCategory, "Stored DPAPI secret has invalid Base64 payload.");
            return string.Empty;
        }

        if (protectedBytes.Length == 0)
        {
            return string.Empty;
        }

        var inPtr = IntPtr.Zero;
        var entropyPtr = IntPtr.Zero;
        var outBlob = new DataBlob();
        try
        {
            inPtr = Marshal.AllocHGlobal(protectedBytes.Length);
            Marshal.Copy(protectedBytes, 0, inPtr, protectedBytes.Length);
            var inBlob = new DataBlob { cbData = protectedBytes.Length, pbData = inPtr };

            entropyPtr = Marshal.AllocHGlobal(EntropyBytes.Length);
            Marshal.Copy(EntropyBytes, 0, entropyPtr, EntropyBytes.Length);
            var entropyBlob = new DataBlob { cbData = EntropyBytes.Length, pbData = entropyPtr };

            if (!CryptUnprotectData(
                    ref inBlob,
                    IntPtr.Zero,
                    ref entropyBlob,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    CryptProtectUiForbidden,
                    out outBlob))
            {
                var win32Error = Marshal.GetLastWin32Error();
                _logger.LogWarning(
                    LogCategory,
                    $"Windows DPAPI CryptUnprotectData failed (Win32 error {win32Error}). Database may have been migrated from another user/machine.");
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

                LocalFree(outBlob.pbData);
            }
        }
    }

    private static void ZeroUnmanagedBuffer(IntPtr ptr, int length)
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

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
