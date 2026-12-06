namespace NetClip.Core.Services;

/// <summary>
/// Canonical process-name normalization helper so rules like "putty" and "putty.exe"
/// or "1Password" and "1Password.exe" are consistently deduplicated and matched.
/// </summary>
public static class ProcessNameNormalizer
{
    public static string NormalizeKey(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return string.Empty;
        }

        var trimmed = processName.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 4)
        {
            trimmed = trimmed[..^4].Trim();
        }

        return trimmed;
    }

    public static bool AreEquivalent(string? a, string? b)
    {
        var keyA = NormalizeKey(a);
        var keyB = NormalizeKey(b);
        return keyA.Length > 0 && string.Equals(keyA, keyB, StringComparison.OrdinalIgnoreCase);
    }
}
