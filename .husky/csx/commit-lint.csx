using System;
using System.IO;
using System.Text.RegularExpressions;

var msgFile = Args.Count > 0 ? Args[0] : null;
if (string.IsNullOrWhiteSpace(msgFile) || !File.Exists(msgFile))
{
    Console.Error.WriteLine("[Husky.Net] Commit message file path was not provided or does not exist.");
    return 1;
}

string firstLine = null;
foreach (var rawLine in File.ReadLines(msgFile))
{
    var trimmed = rawLine.Trim();
    if (trimmed.Length == 0 || trimmed[0] == '#')
    {
        continue;
    }

    firstLine = trimmed;
    break;
}

if (string.IsNullOrWhiteSpace(firstLine))
{
    Console.Error.WriteLine("[Husky.Net] Commit message cannot be empty.");
    return 1;
}

// Allow Git auto-generated merge, revert, fixup, and squash messages
if (firstLine.StartsWith("Merge ", StringComparison.Ordinal) ||
    firstLine.StartsWith("Revert ", StringComparison.Ordinal) ||
    firstLine.StartsWith("fixup! ", StringComparison.Ordinal) ||
    firstLine.StartsWith("squash! ", StringComparison.Ordinal))
{
    return 0;
}

const string pattern = @"^(?:feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert)(?:\([a-zA-Z0-9._/\-]+\))?!?: .{1,100}$";
if (!Regex.IsMatch(firstLine, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine("[Husky.Net] Invalid commit message format (Conventional Commits required).");
    Console.ResetColor();
    Console.WriteLine("Expected: <type>[(<scope>)][!]: <description>");
    Console.WriteLine("Types:    feat, fix, docs, style, refactor, perf, test, build, ci, chore, revert");
    Console.WriteLine("Example:  feat(sync): add handshake retry backoff");
    Console.WriteLine($"Actual:   \"{firstLine}\"");
    return 1;
}

return 0;
