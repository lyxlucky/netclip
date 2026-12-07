using System;
using System.Collections.Generic;
using System.IO;

var violations = new List<string>();

foreach (var file in Args)
{
    if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
    {
        continue;
    }

    var bytes = File.ReadAllBytes(file);
    if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
    {
        violations.Add($"{file}: UTF-8 BOM detected (must be UTF-8 without BOM)");
    }

    if (Array.IndexOf(bytes, (byte)'\r') >= 0)
    {
        violations.Add($"{file}: CR/CRLF line ending detected (must use LF)");
    }

    if (Array.IndexOf(bytes, (byte)'\t') >= 0)
    {
        violations.Add($"{file}: Tab character detected (must use spaces)");
    }
}

if (violations.Count > 0)
{
    Console.ForegroundColor = ConsoleColor.Red;
    Console.WriteLine("[Husky.Net] Staged file encoding/EOL check failed:");
    Console.ResetColor();
    foreach (var v in violations)
    {
        Console.WriteLine($"  - {v}");
    }

    return 1;
}

return 0;
