using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AwesomeAssertions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Data;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Architecture;

[Trait(TestCategories.Key, TestCategories.Architecture)]
[Trait(TestCategories.Key, TestCategories.Compliance)]
public sealed partial class CodeStyleAndHygieneRulesTests
{
    private const int DefaultProductionFileLineCeiling = 1000;

    private static readonly Assembly[] ProductionAssemblies =
    [
        typeof(ClipboardEntry).Assembly,
        typeof(SqliteClipboardRepository).Assembly,
        typeof(WindowsClipboardMonitor).Assembly,
        typeof(NetClip.App.App).Assembly
    ];

    /// <summary>
    /// Exact whitelist for bootstrap logging before Serilog pipeline is initialized.
    /// </summary>
    private static readonly Dictionary<string, int> AllowedConsoleOrDebugWriteCounts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/NetClip.Infrastructure/Logging/NetClipLoggingRuntime.cs"] = 1
    };

    /// <summary>
    /// Legacy shared log EventIds that predate the global uniqueness guardrail.
    /// No new EventId may be shared across distinct event names; legacy entries may only be removed.
    /// </summary>
    private static readonly HashSet<int> LegacySharedEventIdRatchet =
    [
        1090 // NetClip.App/Program.cs: UnhandledAppDomainException + DesktopLifetimeFatal
    ];

    /// <summary>
    /// Per-file ratchet baseline for direct ILogger.Log* calls (prefer [LoggerMessage] source-generated logging).
    /// New files must be 0; existing files may only decrease.
    /// </summary>
    private static readonly Dictionary<string, int> DirectLoggerCallRatchetBaseline = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/NetClip.App/Program.cs"] = 6,
        ["src/NetClip.App/Services/AvaloniaClipboardGateway.cs"] = 5,
        ["src/NetClip.Infrastructure/Logging/DiagnosticsBundleService.cs"] = 2,
        ["src/NetClip.Infrastructure/Updates/GitHubUpdateCheckService.cs"] = 13
    };

    /// <summary>
    /// Per-file ratchet baseline for empty catch blocks across src/.
    /// New files must strictly have 0; existing files may only decrease.
    /// </summary>
    private static readonly Dictionary<string, int> EmptyCatchRatchetBaseline = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/NetClip.App/App.axaml.cs"] = 2,
        ["src/NetClip.App/Controls/LatexFormulaView.axaml.cs"] = 2,
        ["src/NetClip.App/Services/AppIconFactory.cs"] = 1,
        ["src/NetClip.App/Services/AppSessionOrchestrator.cs"] = 20,
        ["src/NetClip.App/Services/FlickerFreeWindowPresenter.cs"] = 5,
        ["src/NetClip.App/Services/FontCatalogService.cs"] = 2,
        ["src/NetClip.App/Services/GlobalHotkeyOrchestrator.cs"] = 5,
        ["src/NetClip.App/Services/ImageInspectionHelper.cs"] = 1,
        ["src/NetClip.App/Services/SingleInstanceGuard.cs"] = 7,
        ["src/NetClip.App/ViewModels/AboutViewModel.cs"] = 3,
        ["src/NetClip.App/ViewModels/LightboxViewModel.cs"] = 1,
        ["src/NetClip.App/ViewModels/MainWindowViewModel.cs"] = 3,
        ["src/NetClip.App/ViewModels/MainWindowViewModel.Fluent.cs"] = 2,
        ["src/NetClip.App/ViewModels/MainWindowViewModel.Ocr.cs"] = 2,
        ["src/NetClip.App/ViewModels/MainWindowViewModel.UrlPreview.cs"] = 1,
        ["src/NetClip.App/ViewModels/Settings/SettingsViewModel.Privacy.cs"] = 1,
        ["src/NetClip.App/ViewModels/Settings/SettingsViewModel.Storage.cs"] = 2,
        ["src/NetClip.App/Views/LanPeerPairingDialog.axaml.cs"] = 1,
        ["src/NetClip.App/Views/SettingsWindow.axaml.cs"] = 1,
        ["src/NetClip.App/Views/TrayPopoverWindow.axaml.cs"] = 1,
        ["src/NetClip.Core/Services/SemanticClassifier.cs"] = 1,
        ["src/NetClip.Core/Services/SpecialPasteTransformer.cs"] = 2,
        ["src/NetClip.Core/Services/UrlExtractionHelper.cs"] = 1,
        ["src/NetClip.Infrastructure/Data/DataTransferService.cs"] = 5,
        ["src/NetClip.Infrastructure/Data/StoragePathResolver.cs"] = 4,
        ["src/NetClip.Infrastructure/Logging/DiagnosticsBundleService.cs"] = 3,
        ["src/NetClip.Infrastructure/Logging/NetClipLoggingRuntime.cs"] = 9,
        ["src/NetClip.Infrastructure/Storage/LocalImageStorageService.cs"] = 1,
        ["src/NetClip.Infrastructure/Sync/LanNetworkHelper.cs"] = 1,
        ["src/NetClip.Infrastructure/Sync/LanSyncService.cs"] = 22,
        ["src/NetClip.Infrastructure/Updates/GitHubUpdateCheckService.cs"] = 3,
        ["src/NetClip.Infrastructure/UrlPreview/HtmlMetadataExtractor.cs"] = 4,
        ["src/NetClip.Infrastructure/UrlPreview/UrlPreviewService.cs"] = 8,
        ["src/NetClip.Platform.Windows/WindowsClipboardGateway.cs"] = 1,
        ["src/NetClip.Platform.Windows/WindowsClipboardMonitor.cs"] = 2,
        ["src/NetClip.Platform.Windows/WindowsForegroundWindowService.cs"] = 2,
        ["src/NetClip.Platform.Windows/WindowsGlobalHotkeyService.cs"] = 3,
        ["src/NetClip.Platform.Windows/WindowsMediaOcrService.cs"] = 2,
        ["src/NetClip.Platform.Windows/WindowsStartupService.cs"] = 1
    };

    /// <summary>
    /// Constant table exempted from ordinary production source file line count ceiling.
    /// </summary>
    private static readonly HashSet<string> LineCountExemptFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "src/NetClip.Core/Localization/LKeys.cs"
    };

    /// <summary>
    /// Per-file line count ratchet baseline for legacy oversized production files (> 1,000 lines).
    /// New files must be &lt;= 1,000 lines; legacy files may only shrink.
    /// </summary>
    private static readonly Dictionary<string, int> OversizedProductionFileRatchetBaseline = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/NetClip.App/App.axaml.cs"] = 1294,
        ["src/NetClip.App/ViewModels/MainWindowViewModel.cs"] = 2916,
        ["src/NetClip.App/ViewModels/MainWindowViewModel.Fluent.cs"] = 1994,
        ["src/NetClip.App/ViewModels/Settings/SettingsViewModel.Storage.cs"] = 1043,
        ["src/NetClip.App/ViewModels/SettingsViewModel.cs"] = 1363,
        ["src/NetClip.Core/Services/ClipboardHistoryService.cs"] = 1556,
        ["src/NetClip.Infrastructure/Data/DataTransferService.cs"] = 1095,
        ["src/NetClip.Infrastructure/Data/SqliteClipboardRepository.cs"] = 1864,
        ["src/NetClip.Infrastructure/Sync/LanSyncService.cs"] = 2425,
        ["src/NetClip.Infrastructure/Updates/GitHubUpdateCheckService.cs"] = 1230,
        ["src/NetClip.Infrastructure/UrlPreview/UrlPreviewService.cs"] = 1141
    };

    [GeneratedRegex(@"\b(?:Console|Debug)\.Write(?:Line)?\s*\(", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ConsoleOrDebugWriteRegex();

    [GeneratedRegex(@"^\s*#pragma\s+warning\s+disable\b", RegexOptions.Multiline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PragmaWarningDisableRegex();

    [GeneratedRegex(@"\[\s*(?:System\.Diagnostics\.CodeAnalysis\.)?SuppressMessage\s*\(([^]]*)\)\s*\]", RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SuppressMessageAttrRegex();

    [GeneratedRegex(@"\bJustification\s*=\s*""([^""]+)""", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NonEmptyJustificationRegex();

    [GeneratedRegex(@"\.Log(?:Trace|Debug|Information|Warning|Error|Critical)\s*\(", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DirectLoggerCallRegex();

    [GeneratedRegex(@"\[\s*(?:Microsoft\.Extensions\.Logging\.)?LoggerMessage\s*\(", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LoggerMessageAttrStartRegex();

    [GeneratedRegex(@"\bEventId\s*=\s*(\d+)\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LoggerMessageEventIdRegex();

    [GeneratedRegex(@"\bstatic\s+partial\s+\w+\s+(\w+)\s*\(", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LoggerMessageMethodNameRegex();

    [GeneratedRegex(@"\bnew\s+(?:Microsoft\.Extensions\.Logging\.)?EventId\s*\(\s*(\d+)\s*(?:,\s*""([^""]+)"")?\s*\)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NewEventIdRegex();

    [GeneratedRegex(@"\bDateTime(?:Offset)?\.(?:Utc)?Now\b", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DirectSystemClockRegex();

    [GeneratedRegex(@"(?:\bnew\s+(?:System\.Text\.RegularExpressions\.)?Regex\s*\(|\bRegex\s+\w+\s*=\s*new\s*\()", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DynamicRegexCtorStartRegex();

    [GeneratedRegex(@"\bcatch(?:\s*\([^)]*\))?(?:\s*when\s*\([^)]*\))?\s*\{\s*(?://[^\n]*\s*|/\*[\s\S]*?\*/\s*)*\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex EmptyCatchRegex();

    [Fact]
    public void AllSourceAndAxamlFiles_MustUseUtf8WithoutBomAndLfLineEndings()
    {
        var repoRoot = LocateRepoRoot();
        var scanRoots = new[]
        {
            Path.Combine(repoRoot, "src"),
            Path.Combine(repoRoot, "tests"),
            Path.Combine(repoRoot, "benchmarks")
        };

        var violations = new List<string>();
        foreach (var root in scanRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var file in EnumerateRepoFiles(root, "*.cs").Concat(EnumerateRepoFiles(root, "*.axaml")))
            {
                var relPath = NormalizeRelPath(repoRoot, file);
                var bytes = File.ReadAllBytes(file);

                if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                {
                    violations.Add($"{relPath}: UTF-8 BOM detected");
                }

                if (Array.IndexOf(bytes, (byte)'\r') >= 0)
                {
                    violations.Add($"{relPath}: CR/CRLF line ending detected (must use LF)");
                }

                if (Array.IndexOf(bytes, (byte)'\t') >= 0)
                {
                    violations.Add($"{relPath}: Tab character detected (must use spaces)");
                }
            }
        }

        violations.Should().BeEmpty(
            "all C# and AXAML files must use UTF-8 without BOM, LF line endings, and spaces for indentation");
    }

    [Fact]
    public void CentralPackageManagement_MustHaveNoUnusedOrInlineVersions()
    {
        var repoRoot = LocateRepoRoot();
        var propsPath = Path.Combine(repoRoot, "Directory.Packages.props");
        File.Exists(propsPath).Should().BeTrue("Directory.Packages.props must exist at repository root");

        var propsDoc = XDocument.Load(propsPath);
        var declaredPackages = propsDoc.Descendants()
            .Where(e => e.Name.LocalName == "PackageVersion")
            .Select(e => e.Attribute("Include")?.Value?.Trim())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        declaredPackages.Should().NotBeEmpty("Directory.Packages.props must declare centrally managed packages");

        var projectAndBuildFiles = Directory.EnumerateFiles(repoRoot, "*.csproj", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(repoRoot, "Directory.Build.props", SearchOption.AllDirectories))
            .Where(p => !IsBuildOutputPath(p))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var referencedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inlineVersionViolations = new List<string>();

        foreach (var file in projectAndBuildFiles)
        {
            var relPath = NormalizeRelPath(repoRoot, file);
            var doc = XDocument.Load(file);
            foreach (var pkgRef in doc.Descendants().Where(e => e.Name.LocalName == "PackageReference"))
            {
                var include = pkgRef.Attribute("Include")?.Value?.Trim();
                if (!string.IsNullOrWhiteSpace(include))
                {
                    referencedPackages.Add(include);
                }

                var hasInlineAttr = pkgRef.Attribute("Version") is not null;
                var hasInlineElem = pkgRef.Elements().Any(c => c.Name.LocalName == "Version");
                if (hasInlineAttr || hasInlineElem)
                {
                    inlineVersionViolations.Add($"{relPath}: PackageReference '{include}' must not specify inline Version");
                }
            }
        }

        var unusedPackages = declaredPackages
            .Except(referencedPackages, StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        inlineVersionViolations.Should().BeEmpty(
            "all package versions must be centrally managed in Directory.Packages.props without inline Version attributes");
        unusedPackages.Should().BeEmpty(
            "Directory.Packages.props must not retain orphan/unused PackageVersion entries");
    }

    [Fact]
    public void AllProductionInterfaces_MustStartWithI()
    {
        var violations = new List<string>();

        foreach (var asm in ProductionAssemblies)
        {
            foreach (var type in asm.GetTypes())
            {
                if (!type.IsInterface || IsCompilerOrXamlGeneratedType(type))
                {
                    continue;
                }

                if (!type.Name.StartsWith('I') || (type.Name.Length > 1 && !char.IsUpper(type.Name[1])))
                {
                    violations.Add(type.FullName ?? type.Name);
                }
            }
        }

        violations.Should().BeEmpty("every interface across all 4 production assemblies must start with 'I' followed by an uppercase letter");
    }

    [Fact]
    public void AllNonUiConcreteProductionClasses_MustBeSealed()
    {
        var allProductionTypes = ProductionAssemblies.SelectMany(a => a.GetTypes()).ToList();
        var typesWithDerivedClasses = allProductionTypes
            .Where(t => t.BaseType is not null && t.BaseType != typeof(object))
            .Select(t => t.BaseType!)
            .ToHashSet();

        var violations = new List<string>();
        foreach (var type in allProductionTypes)
        {
            if (!type.IsClass || type.IsAbstract || type.IsSealed || IsCompilerOrXamlGeneratedType(type))
            {
                continue;
            }

            if (typeof(Delegate).IsAssignableFrom(type))
            {
                continue;
            }

            if (IsAvaloniaUiType(type))
            {
                continue;
            }

            if (typesWithDerivedClasses.Contains(type))
            {
                continue;
            }

            violations.Add(type.FullName ?? type.Name);
        }

        violations.Should().BeEmpty(
            "non-UI concrete production classes without subclasses must be sealed for devirtualization and clear ownership");
    }

    [Fact]
    public void NonUiAsyncMethods_MustEndWithAsyncSuffix()
    {
        var violations = new List<string>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        foreach (var asm in ProductionAssemblies)
        {
            foreach (var type in asm.GetTypes())
            {
                if (IsCompilerOrXamlGeneratedType(type) || IsAvaloniaUiType(type))
                {
                    continue;
                }

                foreach (var method in type.GetMethods(flags))
                {
                    if (method.IsSpecialName ||
                        method.GetCustomAttribute<CompilerGeneratedAttribute>() is not null ||
                        method.Name.Contains('<', StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (method.GetCustomAttribute<AsyncStateMachineAttribute>() is null)
                    {
                        continue;
                    }

                    if (!IsTaskLikeReturnType(method.ReturnType))
                    {
                        continue;
                    }

                    // Skip overrides of external framework/interface methods whose names we don't control
                    if (IsOverrideOfNonNetClipMethod(method))
                    {
                        continue;
                    }

                    if (string.Equals(method.Name, "Main", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!method.Name.EndsWith("Async", StringComparison.Ordinal))
                    {
                        violations.Add($"{type.FullName}.{method.Name}");
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "non-UI async Task/ValueTask methods in production code must end with the 'Async' suffix");
    }

    [Fact]
    public void ProductionCode_MustNotUseConsoleOrDebugWrite()
    {
        var repoRoot = LocateRepoRoot();
        var srcDir = Path.Combine(repoRoot, "src");
        var violations = new List<string>();

        foreach (var file in EnumerateRepoFiles(srcDir, "*.cs"))
        {
            var relPath = NormalizeRelPath(repoRoot, file);
            var stripped = StripCommentsAndVerbatimOrQuotedStrings(File.ReadAllText(file), stripStrings: false);
            var count = ConsoleOrDebugWriteRegex().Count(stripped);
            var allowed = AllowedConsoleOrDebugWriteCounts.GetValueOrDefault(relPath, 0);

            if (count > allowed)
            {
                violations.Add($"{relPath}: found {count} Console/Debug.Write* call(s), allowed {allowed}");
            }
        }

        violations.Should().BeEmpty(
            "production code must use structured ILogger logging instead of Console.Write* or Debug.Write*");
    }

    [Fact]
    public void ProductionCode_MustNotContainUnjustifiedWarningSuppressions()
    {
        var repoRoot = LocateRepoRoot();
        var srcDir = Path.Combine(repoRoot, "src");
        var pragmaViolations = new List<string>();
        var suppressMsgViolations = new List<string>();

        foreach (var file in EnumerateRepoFiles(srcDir, "*.cs"))
        {
            var relPath = NormalizeRelPath(repoRoot, file);
            var content = File.ReadAllText(file);

            foreach (Match m in PragmaWarningDisableRegex().Matches(content))
            {
                pragmaViolations.Add($"{relPath}: line {GetLineNumber(content, m.Index)} contains #pragma warning disable");
            }

            var stripped = StripCommentsAndVerbatimOrQuotedStrings(content, stripStrings: false);
            foreach (Match m in SuppressMessageAttrRegex().Matches(stripped))
            {
                var argsText = m.Groups[1].Value;
                var justMatch = NonEmptyJustificationRegex().Match(argsText);
                if (!justMatch.Success || string.IsNullOrWhiteSpace(justMatch.Groups[1].Value))
                {
                    suppressMsgViolations.Add($"{relPath}: line {GetLineNumber(content, m.Index)} [SuppressMessage] lacks non-empty Justification");
                }
            }
        }

        pragmaViolations.Should().BeEmpty(
            "production code must configure analyzer severities in .editorconfig rather than scattering #pragma warning disable");
        suppressMsgViolations.Should().BeEmpty(
            "any [SuppressMessage] attribute in production code must provide a non-empty Justification");
    }

    [Fact]
    public void ProductionLogging_MustNeverUseStringInterpolation_AndRespectDirectCallRatchet()
    {
        var repoRoot = LocateRepoRoot();
        var srcDir = Path.Combine(repoRoot, "src");
        var interpolationViolations = new List<string>();
        var ratchetViolations = new List<string>();
        var totalDirectCalls = 0;

        foreach (var file in EnumerateRepoFiles(srcDir, "*.cs"))
        {
            var relPath = NormalizeRelPath(repoRoot, file);
            var content = File.ReadAllText(file);
            var stripped = StripCommentsAndVerbatimOrQuotedStrings(content, stripStrings: false);
            var matches = DirectLoggerCallRegex().Matches(stripped);

            if (matches.Count == 0)
            {
                continue;
            }

            totalDirectCalls += matches.Count;
            var baseline = DirectLoggerCallRatchetBaseline.GetValueOrDefault(relPath, 0);
            if (matches.Count > baseline)
            {
                ratchetViolations.Add($"{relPath}: found {matches.Count} direct ILogger.Log* call(s), ratchet ceiling is {baseline} (use [LoggerMessage] instead)");
            }

            foreach (Match m in matches)
            {
                var openParenIdx = stripped.IndexOf('(', m.Index);
                if (openParenIdx < 0)
                {
                    continue;
                }

                var callArgs = ExtractBalancedParenContents(stripped, openParenIdx);
                if (callArgs.Contains("$\"", StringComparison.Ordinal) ||
                    callArgs.Contains("$@\"", StringComparison.Ordinal) ||
                    callArgs.Contains("@$\"", StringComparison.Ordinal))
                {
                    interpolationViolations.Add($"{relPath}: line {GetLineNumber(stripped, m.Index)} uses interpolated string inside ILogger.Log* call");
                }
            }
        }

        var totalBaseline = DirectLoggerCallRatchetBaseline.Values.Sum();
        interpolationViolations.Should().BeEmpty(
            "ILogger.Log* calls must never pass interpolated strings; use structured message templates or [LoggerMessage]");
        ratchetViolations.Should().BeEmpty(
            "new direct ILogger.Log* calls are forbidden; define [LoggerMessage] source-generated log methods instead");
        totalDirectCalls.Should().BeLessThanOrEqualTo(
            totalBaseline,
            "total direct ILogger.Log* calls in production code must not exceed the ratchet ceiling");
    }

    [Fact]
    public void ProductionLogging_EventIds_MustBeUniqueAcrossDistinctEventNames()
    {
        var repoRoot = LocateRepoRoot();
        var srcDir = Path.Combine(repoRoot, "src");
        var eventMap = new Dictionary<int, Dictionary<string, List<string>>>();

        static void RecordEvent(
            Dictionary<int, Dictionary<string, List<string>>> map,
            int eventId,
            string eventName,
            string location)
        {
            if (!map.TryGetValue(eventId, out var byName))
            {
                byName = new Dictionary<string, List<string>>(StringComparer.Ordinal);
                map[eventId] = byName;
            }

            if (!byName.TryGetValue(eventName, out var locations))
            {
                locations = [];
                byName[eventName] = locations;
            }

            locations.Add(location);
        }

        foreach (var file in EnumerateRepoFiles(srcDir, "*.cs"))
        {
            var relPath = NormalizeRelPath(repoRoot, file);
            var stripped = StripCommentsAndVerbatimOrQuotedStrings(File.ReadAllText(file), stripStrings: false);

            foreach (Match m in LoggerMessageAttrStartRegex().Matches(stripped))
            {
                var openParenIdx = stripped.IndexOf('(', m.Index);
                if (openParenIdx < 0)
                {
                    continue;
                }

                var attrArgs = ExtractBalancedParenContents(stripped, openParenIdx);
                var eventIdMatch = LoggerMessageEventIdRegex().Match(attrArgs);
                if (!eventIdMatch.Success || !int.TryParse(eventIdMatch.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var eventId))
                {
                    continue;
                }

                var afterAttrIdx = openParenIdx + attrArgs.Length + 2;
                var methodMatch = afterAttrIdx < stripped.Length
                    ? LoggerMessageMethodNameRegex().Match(stripped, afterAttrIdx)
                    : Match.Empty;
                var eventName = methodMatch.Success ? methodMatch.Groups[1].Value : "<unknown>";
                RecordEvent(eventMap, eventId, eventName, $"{relPath}:{GetLineNumber(stripped, m.Index)}");
            }

            foreach (Match m in NewEventIdRegex().Matches(stripped))
            {
                if (!int.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var eventId))
                {
                    continue;
                }

                var eventName = m.Groups[2].Success && !string.IsNullOrWhiteSpace(m.Groups[2].Value)
                    ? m.Groups[2].Value
                    : "<unnamed>";
                RecordEvent(eventMap, eventId, eventName, $"{relPath}:{GetLineNumber(stripped, m.Index)}");
            }
        }

        eventMap.Count.Should().BeGreaterThan(
            100,
            "the EventId scanner must actively discover structured log definitions across src/");

        var collisions = new List<string>();
        foreach (var (eventId, byName) in eventMap.OrderBy(kv => kv.Key))
        {
            if (byName.Count <= 1 || LegacySharedEventIdRatchet.Contains(eventId))
            {
                continue;
            }

            var detail = string.Join(
                "; ",
                byName.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => $"{kv.Key} ({string.Join(", ", kv.Value)})"));
            collisions.Add($"EventId {eventId}: {detail}");
        }

        collisions.Should().BeEmpty(
            "every structured log EventId across [LoggerMessage] and new EventId(...) in src/ must map to a single unique event name");
    }

    [Fact]
    public void CoreServices_MustUseTimeProvider_InsteadOfDirectSystemClock()
    {
        var repoRoot = LocateRepoRoot();
        var coreServicesDir = Path.Combine(repoRoot, "src", "NetClip.Core", "Services");
        Directory.Exists(coreServicesDir).Should().BeTrue();

        var violations = new List<string>();
        foreach (var file in EnumerateRepoFiles(coreServicesDir, "*.cs"))
        {
            var relPath = NormalizeRelPath(repoRoot, file);
            var stripped = StripCommentsAndVerbatimOrQuotedStrings(File.ReadAllText(file), stripStrings: true);
            foreach (Match m in DirectSystemClockRegex().Matches(stripped))
            {
                violations.Add($"{relPath}: line {GetLineNumber(stripped, m.Index)} calls {m.Value}");
            }
        }

        violations.Should().BeEmpty(
            "NetClip.Core/Services must inject TimeProvider instead of calling DateTime(Offset).(Utc)Now directly");
    }

    [Fact]
    public void DynamicRegexInstantiations_MustAlwaysSpecifyMatchTimeout()
    {
        var repoRoot = LocateRepoRoot();
        var srcDir = Path.Combine(repoRoot, "src");
        var violations = new List<string>();

        foreach (var file in EnumerateRepoFiles(srcDir, "*.cs"))
        {
            var relPath = NormalizeRelPath(repoRoot, file);
            var content = File.ReadAllText(file);
            var stripped = StripCommentsAndVerbatimOrQuotedStrings(content, stripStrings: false);

            foreach (Match m in DynamicRegexCtorStartRegex().Matches(stripped))
            {
                var openParenIdx = stripped.IndexOf('(', m.Index);
                if (openParenIdx < 0)
                {
                    continue;
                }

                var argsText = ExtractBalancedParenContents(stripped, openParenIdx);
                var argCount = CountTopLevelArguments(argsText);
                if (argCount < 3)
                {
                    violations.Add($"{relPath}: line {GetLineNumber(stripped, m.Index)} instantiates Regex with {argCount} argument(s) instead of specifying a matchTimeout");
                }
            }
        }

        violations.Should().BeEmpty(
            "every dynamic Regex instantiation in production code must specify an explicit matchTimeout to prevent ReDoS");
    }

    [Fact]
    public void EmptyCatchBlocks_MustNotExceedPerFileRatchetBaseline()
    {
        var repoRoot = LocateRepoRoot();
        var srcDir = Path.Combine(repoRoot, "src");
        var violations = new List<string>();

        foreach (var file in EnumerateRepoFiles(srcDir, "*.cs"))
        {
            var relPath = NormalizeRelPath(repoRoot, file);
            var content = File.ReadAllText(file);
            var count = EmptyCatchRegex().Count(content);
            var baseline = EmptyCatchRatchetBaseline.GetValueOrDefault(relPath, 0);

            if (count > baseline)
            {
                violations.Add($"{relPath}: found {count} empty catch block(s), ratchet ceiling is {baseline}");
            }
        }

        violations.Should().BeEmpty(
            "empty catch blocks must never be added to new files or exceed per-file ratchet baselines in legacy files");
    }

    [Fact]
    public void ProductionSourceFiles_MustNotExceedLineCountCeilingOrRatchet()
    {
        var repoRoot = LocateRepoRoot();
        var srcDir = Path.Combine(repoRoot, "src");
        var violations = new List<string>();

        foreach (var file in EnumerateRepoFiles(srcDir, "*.cs"))
        {
            var relPath = NormalizeRelPath(repoRoot, file);
            if (LineCountExemptFiles.Contains(relPath))
            {
                continue;
            }

            var lineCount = File.ReadLines(file).Count();
            var ceiling = OversizedProductionFileRatchetBaseline.GetValueOrDefault(relPath, DefaultProductionFileLineCeiling);
            if (lineCount > ceiling)
            {
                violations.Add($"{relPath}: {lineCount} lines exceeds ceiling of {ceiling} lines");
            }
        }

        violations.Should().BeEmpty(
            "new production C# files must not exceed 1,000 lines, and legacy oversized files must not grow beyond their ratchet baseline");
    }

    private static bool IsCompilerOrXamlGeneratedType(Type type)
    {
        if (type.GetCustomAttribute<CompilerGeneratedAttribute>() is not null)
        {
            return true;
        }

        var fullName = type.FullName ?? type.Name;
        return fullName.Contains('<', StringComparison.Ordinal) ||
               fullName.StartsWith("CompiledAvaloniaXaml.", StringComparison.Ordinal) ||
               fullName.StartsWith("Avalonia.", StringComparison.Ordinal);
    }

    private static bool IsAvaloniaUiType(Type type)
    {
        var ns = type.Namespace ?? string.Empty;
        return ns.StartsWith("NetClip.App.Views", StringComparison.Ordinal) ||
               ns.StartsWith("NetClip.App.Controls", StringComparison.Ordinal) ||
               type == typeof(NetClip.App.App);
    }

    private static bool IsTaskLikeReturnType(Type returnType)
    {
        if (returnType == typeof(Task) || returnType == typeof(ValueTask))
        {
            return true;
        }

        if (!returnType.IsGenericType)
        {
            return false;
        }

        var genericDef = returnType.GetGenericTypeDefinition();
        return genericDef == typeof(Task<>) || genericDef == typeof(ValueTask<>);
    }

    private static bool IsOverrideOfNonNetClipMethod(MethodInfo method)
    {
        var baseDef = method.GetBaseDefinition();
        if (baseDef.DeclaringType is not null &&
            baseDef.DeclaringType != method.DeclaringType &&
            !(baseDef.DeclaringType.Assembly.GetName().Name?.StartsWith("NetClip", StringComparison.Ordinal) ?? false))
        {
            return true;
        }

        if (method.DeclaringType is null)
        {
            return false;
        }

        foreach (var iface in method.DeclaringType.GetInterfaces())
        {
            if (iface.Assembly.GetName().Name?.StartsWith("NetClip", StringComparison.Ordinal) ?? false)
            {
                continue;
            }

            var map = method.DeclaringType.GetInterfaceMap(iface);
            if (Array.IndexOf(map.TargetMethods, method) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> EnumerateRepoFiles(string rootDir, string searchPattern)
        => Directory.EnumerateFiles(rootDir, searchPattern, SearchOption.AllDirectories)
            .Where(p => !IsBuildOutputPath(p))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

    private static bool IsBuildOutputPath(string path)
        => path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
           path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeRelPath(string repoRoot, string fullPath)
        => Path.GetRelativePath(repoRoot, fullPath).Replace('\\', '/');

    private static int GetLineNumber(string text, int index)
    {
        var line = 1;
        for (var i = 0; i < index && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }

    /// <summary>
    /// Strips C# comments (and optionally string literal bodies) while preserving newlines so line numbers stay exact.
    /// </summary>
    private static string StripCommentsAndVerbatimOrQuotedStrings(string source, bool stripStrings)
    {
        var sb = new StringBuilder(source.Length);
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            var next = i + 1 < source.Length ? source[i + 1] : '\0';

            // Single-line comment
            if (c == '/' && next == '/')
            {
                while (i < source.Length && source[i] != '\n')
                {
                    sb.Append(' ');
                    i++;
                }

                continue;
            }

            // Multi-line comment
            if (c == '/' && next == '*')
            {
                sb.Append("  ");
                i += 2;
                while (i < source.Length)
                {
                    if (source[i] == '*' && i + 1 < source.Length && source[i + 1] == '/')
                    {
                        sb.Append("  ");
                        i += 2;
                        break;
                    }

                    sb.Append(source[i] == '\n' ? '\n' : ' ');
                    i++;
                }

                continue;
            }

            // Verbatim string @"..." (including $@"..." / @$"...")
            if ((c == '@' && next == '"') ||
                (c == '$' && next == '@' && i + 2 < source.Length && source[i + 2] == '"') ||
                (c == '@' && next == '$' && i + 2 < source.Length && source[i + 2] == '"'))
            {
                var prefixLen = c == '@' && next == '"' ? 2 : 3;
                sb.Append(source, i, prefixLen);
                i += prefixLen;
                while (i < source.Length)
                {
                    if (source[i] == '"')
                    {
                        if (i + 1 < source.Length && source[i + 1] == '"')
                        {
                            sb.Append(stripStrings ? "  " : "\"\"");
                            i += 2;
                            continue;
                        }

                        sb.Append('"');
                        i++;
                        break;
                    }

                    sb.Append(stripStrings ? (source[i] == '\n' ? '\n' : ' ') : source[i]);
                    i++;
                }

                continue;
            }

            // Regular or interpolated string "..."
            if (c == '"' || (c == '$' && next == '"'))
            {
                var prefixLen = c == '$' ? 2 : 1;
                sb.Append(source, i, prefixLen);
                i += prefixLen;
                while (i < source.Length)
                {
                    if (source[i] == '\\' && i + 1 < source.Length)
                    {
                        sb.Append(stripStrings ? "  " : source.AsSpan(i, 2));
                        i += 2;
                        continue;
                    }

                    if (source[i] == '"')
                    {
                        sb.Append('"');
                        i++;
                        break;
                    }

                    sb.Append(stripStrings ? (source[i] == '\n' ? '\n' : ' ') : source[i]);
                    i++;
                }

                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private static string ExtractBalancedParenContents(string text, int openParenIndex)
    {
        var depth = 0;
        var inString = false;
        var isVerbatim = false;
        var inChar = false;

        for (var i = openParenIndex; i < text.Length; i++)
        {
            var c = text[i];

            if (inString)
            {
                if (isVerbatim)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            i++;
                        }
                        else
                        {
                            inString = false;
                            isVerbatim = false;
                        }
                    }
                }
                else if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (inChar)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '\'')
                {
                    inChar = false;
                }

                continue;
            }

            if (c == '@' && i + 1 < text.Length && text[i + 1] == '"')
            {
                inString = true;
                isVerbatim = true;
                i++;
                continue;
            }

            if (c == '"')
            {
                inString = true;
                continue;
            }

            if (c == '\'')
            {
                inChar = true;
                continue;
            }

            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return text.Substring(openParenIndex + 1, i - openParenIndex - 1);
                }
            }
        }

        return string.Empty;
    }

    private static int CountTopLevelArguments(string argsText)
    {
        if (string.IsNullOrWhiteSpace(argsText))
        {
            return 0;
        }

        var count = 1;
        var parenDepth = 0;
        var bracketDepth = 0;
        var braceDepth = 0;
        var inString = false;
        var isVerbatim = false;
        var inChar = false;

        for (var i = 0; i < argsText.Length; i++)
        {
            var c = argsText[i];

            if (inString)
            {
                if (isVerbatim)
                {
                    if (c == '"')
                    {
                        if (i + 1 < argsText.Length && argsText[i + 1] == '"')
                        {
                            i++;
                        }
                        else
                        {
                            inString = false;
                            isVerbatim = false;
                        }
                    }
                }
                else if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (inChar)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '\'')
                {
                    inChar = false;
                }

                continue;
            }

            if (c == '@' && i + 1 < argsText.Length && argsText[i + 1] == '"')
            {
                inString = true;
                isVerbatim = true;
                i++;
                continue;
            }

            if (c == '"')
            {
                inString = true;
                continue;
            }

            if (c == '\'')
            {
                inChar = true;
                continue;
            }

            switch (c)
            {
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    parenDepth--;
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    bracketDepth--;
                    break;
                case '{':
                    braceDepth++;
                    break;
                case '}':
                    braceDepth--;
                    break;
                case ',' when parenDepth == 0 && bracketDepth == 0 && braceDepth == 0:
                    count++;
                    break;
            }
        }

        return count;
    }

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
