using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AwesomeAssertions;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Architecture;

[Trait(TestCategories.Key, TestCategories.Architecture)]
[Trait(TestCategories.Key, TestCategories.Compliance)]
public sealed partial class PlainLanguageGuardrailTests
{
    private static readonly string[] UserFacingAxamlAttributes =
    [
        "Text",
        "Content",
        "Title",
        "PlaceholderText",
        "ToolTip.Tip",
        "AutomationProperties.Name",
        "AutomationProperties.HelpText",
        "Header"
    ];

    private static readonly string[] ForbiddenCatalogTerms =
    [
        "text/plain",
        "text/uri-list",
        "application/x-tex",
        "application/x-windows-hdrop",
        "application/xaml+xml",
        "CF_UNICODETEXT",
        "CF_HDROP",
        "CF_DIB",
        "32-bit RGBA",
        "Skia",
        "离屏画布",
        "offscreen canvas",
        "250ms 防抖",
        "250ms debounce",
        "ERROR_FILE_NOT_FOUND",
        "AUTH_TAG_MISMATCH",
        "WinRT",
        "Windows.Media.Ocr",
        "PBKDF2",
        "ECDHE",
        "SHA-256"
    ];

    private static readonly string[] ForbiddenAxamlTerms =
    [
        "SHA-256",
        "32-bit RGBA",
        "CF_HDROP",
        "HDROP",
        "CF_UNICODETEXT",
        "CF_DIB",
        "text/uri-list",
        "application/x-tex",
        "text/plain",
        "Skia"
    ];

    private static readonly string[] ForbiddenViewModelOutputLiterals =
    [
        "text/uri-list",
        "text/plain",
        "application/x-tex",
        "CF_UNICODETEXT",
        "CF_HDROP",
        "PNG / CF_DIB",
        "32-bit RGBA"
    ];

    /// <summary>
    /// Legacy localization keys scheduled for plain-language rewrites in upcoming issues (#6-#9).
    /// Keys may only be removed as those issues land; no new key may introduce forbidden terms.
    /// </summary>
    private static readonly HashSet<string> LegacyCatalogKeyRatchet = new(StringComparer.Ordinal)
    {
        "Infra.Lan.ErrCodeAuthTagMismatch",
        "Infra.Lan.KeyVerifyFailed",
        "Infra.Lan.UnsupportedFilePaths",
        "LanPairing.FingerprintHint",
        "LanPairing.FingerprintMatched",
        "Settings.General.AutoCheckUpdatesDesc",
        "Settings.Lan.Desc",
        "Settings.Lan.ListenerRunningStatus",
        "Settings.Lan.SharedKeyLabel",
        "Settings.Ocr.CloudPrivacyNotice",
        "Settings.Ocr.WinDesc",
        "Settings.Ocr.WinStatusDesc",
        "Settings.Privacy.UrlLoadImagesDesc",
        "Settings.Storage.LosslessPngDesc",
        "Windows.Ocr.OsUnsupported",
        "Workbench.BrokenFileErrCode"
    };

    /// <summary>
    /// Per-file AXAML ratchet baseline for legacy views awaiting decluttering (#6).
    /// Counts distinct violating user-facing attributes; values may only shrink.
    /// </summary>
    private static readonly Dictionary<string, int> LegacyAxamlRatchetBaseline = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Views/WorkbenchView.axaml"] = 3
    };

    [GeneratedRegex(@"""([^""\\]*(?:\\.[^""\\]*)*)""", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DoubleQuotedLiteralRegex();

    [Fact]
    public void LocalizationCatalogs_MustNotIntroduceForbiddenTechnicalTerms()
    {
        var violations = new List<string>();
        var activeRatchetHits = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in new[] { "zh-CN.json", "en-US.json" })
        {
            var catalog = LoadCatalog(file);
            foreach (var (key, value) in catalog)
            {
                var matched = ForbiddenCatalogTerms
                    .Where(term => value.Contains(term, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (matched.Count == 0)
                {
                    continue;
                }

                if (LegacyCatalogKeyRatchet.Contains(key))
                {
                    activeRatchetHits.Add(key);
                    continue;
                }

                violations.Add($"{file} [{key}]: contains forbidden term(s) [{string.Join(", ", matched)}]");
            }
        }

        violations.Should().BeEmpty(
            "user-facing localization strings must use plain language (CONTEXT.md / ADR-0001) instead of raw MIME types, Win32 format IDs, or low-level implementation jargon");

        var staleRatchetKeys = LegacyCatalogKeyRatchet
            .Except(activeRatchetHits, StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();
        staleRatchetKeys.Should().BeEmpty(
            "cleaned localization keys must be removed from LegacyCatalogKeyRatchet so the ratchet only tightens");
    }

    [Fact]
    public void AxamlViewsAndControls_UserFacingAttributes_MustRespectPlainLanguageRatchet()
    {
        var appDir = Path.Combine(LocateRepoRoot(), "src", "NetClip.App");
        var attrSet = UserFacingAxamlAttributes.ToHashSet(StringComparer.Ordinal);
        var violations = new List<string>();

        var files = Directory.EnumerateFiles(appDir, "*.axaml", SearchOption.AllDirectories)
            .Where(p => !IsBuildOutputPath(p))
            .Where(p =>
            {
                var rel = NormalizeRelPath(appDir, p);
                return rel.StartsWith("Views/", StringComparison.OrdinalIgnoreCase) ||
                       rel.StartsWith("Controls/", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var relPath = NormalizeRelPath(appDir, file);
            var doc = XDocument.Load(file);
            var fileHits = new List<string>();

            foreach (var elem in doc.Descendants())
            {
                foreach (var attr in elem.Attributes())
                {
                    if (!attrSet.Contains(attr.Name.LocalName))
                    {
                        continue;
                    }

                    var value = attr.Value.Trim();
                    if (string.IsNullOrEmpty(value) || (value.StartsWith('{') && value.EndsWith('}')))
                    {
                        continue;
                    }

                    var matched = ForbiddenAxamlTerms
                        .FirstOrDefault(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));
                    if (matched is not null)
                    {
                        fileHits.Add($"<{elem.Name.LocalName} {attr.Name.LocalName}=\"{value}\"> ({matched})");
                    }
                }
            }

            var baseline = LegacyAxamlRatchetBaseline.GetValueOrDefault(relPath, 0);
            if (fileHits.Count > baseline)
            {
                violations.Add($"{relPath}: found {fileHits.Count} forbidden term(s), ratchet ceiling is {baseline}: {string.Join("; ", fileHits)}");
            }
        }

        violations.Should().BeEmpty(
            "AXAML views and controls must not introduce hardcoded technical identifiers (SHA-256, 32-bit RGBA, HDROP, raw MIME, Skia)");
    }

    [Fact]
    public void ViewModels_MustNotReturnHardcodedMimeOrWin32FormatLiterals()
    {
        var repoRoot = LocateRepoRoot();
        var vmDir = Path.Combine(repoRoot, "src", "NetClip.App", "ViewModels");
        var violations = new List<string>();

        foreach (var file in Directory.EnumerateFiles(vmDir, "*.cs", SearchOption.AllDirectories)
                     .Where(p => !IsBuildOutputPath(p))
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var relPath = NormalizeRelPath(repoRoot, file);
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = StripLineComment(lines[i]);
                foreach (Match m in DoubleQuotedLiteralRegex().Matches(line))
                {
                    var literal = m.Groups[1].Value;
                    // Skip switch-pattern arms matching incoming HTTP Content-Type headers (e.g., "text/plain" => ...)
                    var trailing = line[(m.Index + m.Length)..].TrimStart();
                    if (trailing.StartsWith("=>", StringComparison.Ordinal) ||
                        trailing.StartsWith("or ", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var matched = ForbiddenViewModelOutputLiterals
                        .FirstOrDefault(term => literal.Contains(term, StringComparison.OrdinalIgnoreCase));
                    if (matched is not null)
                    {
                        violations.Add($"{relPath}:{i + 1}: literal \"{literal}\" exposes forbidden token '{matched}'");
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "ViewModels must route clip/format display strings through IClipDisplayFormatter or LKeys instead of returning raw MIME/Win32 literals");
    }

    private static string StripLineComment(string line)
    {
        var inQuotes = false;
        for (var i = 0; i < line.Length - 1; i++)
        {
            if (line[i] == '"' && (i == 0 || line[i - 1] != '\\'))
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes && line[i] == '/' && line[i + 1] == '/')
            {
                return line[..i];
            }
        }

        return line;
    }

    private static Dictionary<string, string> LoadCatalog(string fileName)
    {
        var path = Path.Combine(LocateRepoRoot(), "src", "NetClip.Core", "Localization", "Resources", fileName);
        var json = File.ReadAllText(path);
        var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        dict.Should().NotBeNull();
        return dict!;
    }

    private static bool IsBuildOutputPath(string path)
        => path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
           path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeRelPath(string rootDir, string fullPath)
        => Path.GetRelativePath(rootDir, fullPath).Replace('\\', '/');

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

        throw new DirectoryNotFoundException("Could not locate NetClip.sln.");
    }
}
