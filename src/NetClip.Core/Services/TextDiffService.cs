using System.Text;
using NetClip.Core.Localization;

namespace NetClip.Core.Services;

public sealed record TextDiffResult(
    int AddedLines,
    int RemovedLines,
    int UnchangedLines,
    string UnifiedDiffText,
    bool WasTruncated = false)
{
    public bool AreIdentical => AddedLines == 0 && RemovedLines == 0;
    public string SummaryLabel => AreIdentical
        ? Loc.T(LKeys.Core_Diff_Identical)
        : Loc.F(LKeys.Core_Diff_Summary, AddedLines, RemovedLines, UnchangedLines);
}

/// <summary>
/// Bounded line-level LCS diff engine producing unified diff output for comparing clipboard entries.
/// </summary>
public static class TextDiffService
{
    public const int MaxDiffLinesPerSide = 600;

    public static TextDiffResult ComputeUnifiedDiff(
        string? leftText,
        string? rightText,
        string? leftLabel = null,
        string? rightLabel = null)
    {
        var effectiveLeftLabel = leftLabel ?? Loc.T(LKeys.Core_Diff_DefaultLeftLabel);
        var effectiveRightLabel = rightLabel ?? Loc.T(LKeys.Core_Diff_DefaultRightLabel);
        var leftAll = SplitNormalizedLines(leftText);
        var rightAll = SplitNormalizedLines(rightText);

        var truncated = leftAll.Length > MaxDiffLinesPerSide || rightAll.Length > MaxDiffLinesPerSide;
        var a = leftAll.Length > MaxDiffLinesPerSide ? leftAll[..MaxDiffLinesPerSide] : leftAll;
        var b = rightAll.Length > MaxDiffLinesPerSide ? rightAll[..MaxDiffLinesPerSide] : rightAll;

        var m = a.Length;
        var n = b.Length;

        // Standard DP LCS table (bounded to <= 600x600 => <= 1.44 MB stack-free heap & < 5ms)
        var dp = new int[m + 1, n + 1];
        for (var i = m - 1; i >= 0; i--)
        {
            for (var j = n - 1; j >= 0; j--)
            {
                dp[i, j] = string.Equals(a[i], b[j], StringComparison.Ordinal)
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var sb = new StringBuilder();
        sb.Append("--- ").AppendLine(effectiveLeftLabel);
        sb.Append("+++ ").AppendLine(effectiveRightLabel);
        sb.Append("@@ -1,").Append(m).Append(" +1,").Append(n).AppendLine(" @@");

        var added = 0;
        var removed = 0;
        var unchanged = 0;
        var x = 0;
        var y = 0;

        while (x < m && y < n)
        {
            if (string.Equals(a[x], b[y], StringComparison.Ordinal))
            {
                sb.Append("  ").AppendLine(a[x]);
                unchanged++;
                x++;
                y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                sb.Append("- ").AppendLine(a[x]);
                removed++;
                x++;
            }
            else
            {
                sb.Append("+ ").AppendLine(b[y]);
                added++;
                y++;
            }
        }

        while (x < m)
        {
            sb.Append("- ").AppendLine(a[x]);
            removed++;
            x++;
        }

        while (y < n)
        {
            sb.Append("+ ").AppendLine(b[y]);
            added++;
            y++;
        }

        if (truncated)
        {
            sb.AppendLine(Loc.F(LKeys.Core_Diff_TruncatedHeader, MaxDiffLinesPerSide));
        }

        return new TextDiffResult(added, removed, unchanged, sb.ToString().TrimEnd(), truncated);
    }

    private static string[] SplitNormalizedLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<string>();
        }

        return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    }
}
