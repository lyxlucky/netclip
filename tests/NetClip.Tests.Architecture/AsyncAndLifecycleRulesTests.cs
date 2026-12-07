using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Data;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Architecture;

[Trait(TestCategories.Key, TestCategories.Architecture)]
public sealed partial class AsyncAndLifecycleRulesTests
{
    [GeneratedRegex(@"\[(?:Fact|Theory|AvaloniaFact|AvaloniaTheory)\b", RegexOptions.Compiled)]
    private static partial Regex TestMethodAttrRegex();

    [GeneratedRegex(@"\[Trait\(\s*TestCategories\.Key\s*,\s*TestCategories\.(\w+)\s*\)\]", RegexOptions.Compiled)]
    private static partial Regex CategoryTraitRegex();
    [Fact]
    public void NonViewProductionCode_MustNeverContainAsyncVoidMethods()
    {
        var assemblies = new[]
        {
            typeof(ClipboardEntry).Assembly,
            typeof(SqliteClipboardRepository).Assembly,
            typeof(WindowsClipboardMonitor).Assembly,
            typeof(NetClip.App.App).Assembly
        };

        var violations = new List<string>();
        foreach (var asm in assemblies)
        {
            foreach (var type in asm.GetTypes())
            {
                // UI event handlers in Views / Controls / App are allowed; domain, infra, platform, services, and VMs are forbidden
                var ns = type.Namespace ?? string.Empty;
                if (ns.StartsWith("NetClip.App.Views", StringComparison.Ordinal) ||
                    ns.StartsWith("NetClip.App.Controls", StringComparison.Ordinal) ||
                    type == typeof(NetClip.App.App))
                {
                    continue;
                }

                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                foreach (var method in type.GetMethods(flags))
                {
                    if (method.ReturnType == typeof(void) &&
                        method.GetCustomAttribute<AsyncStateMachineAttribute>() is not null)
                    {
                        violations.Add($"{type.FullName}.{method.Name}");
                    }
                }
            }
        }

        violations.Should().BeEmpty(
            "async void outside UI event handlers causes unobserved crashes; use Task/ValueTask instead");
    }

    [Fact]
    public void ServicesInCoreAndInfrastructure_ShouldBeSealedOrStatic()
    {
        var assemblies = new[]
        {
            typeof(ClipboardEntry).Assembly,
            typeof(SqliteClipboardRepository).Assembly
        };

        var unsealedServices = new List<string>();
        foreach (var asm in assemblies)
        {
            foreach (var type in asm.GetTypes())
            {
                if (!type.IsClass || type.IsAbstract || type.IsNested || !type.IsPublic)
                {
                    continue;
                }

                if (type.Name.EndsWith("Service", StringComparison.Ordinal) ||
                    type.Name.EndsWith("Repository", StringComparison.Ordinal))
                {
                    if (!type.IsSealed)
                    {
                        unsealedServices.Add(type.FullName ?? type.Name);
                    }
                }
            }
        }

        unsealedServices.Should().BeEmpty(
            "concrete Services and Repositories should be sealed for devirtualization and clear ownership");
    }

    [Fact]
    public void AllTestFiles_MustDeclareAtLeastOneValidCategoryTrait()
    {
        var validCategories = typeof(TestCategories)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && !f.IsInitOnly && f.FieldType == typeof(string) && f.Name != nameof(TestCategories.Key))
            .Select(f => f.Name)
            .ToHashSet(StringComparer.Ordinal);

        var repoRoot = LocateRepoRoot();
        var testRoots = new[]
        {
            Path.Combine(repoRoot, "tests", "NetClip.Tests"),
            Path.Combine(repoRoot, "tests", "NetClip.Tests.Ui"),
            Path.Combine(repoRoot, "tests", "NetClip.Tests.E2E"),
            Path.Combine(repoRoot, "tests", "NetClip.Tests.Architecture")
        };

        var missingTraitFiles = new List<string>();
        var unknownCategoryRefs = new List<string>();

        foreach (var root in testRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                    file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var content = File.ReadAllText(file);
                if (!TestMethodAttrRegex().IsMatch(content))
                {
                    continue;
                }

                var relPath = Path.GetRelativePath(repoRoot, file);
                var matches = CategoryTraitRegex().Matches(content);
                if (matches.Count == 0)
                {
                    missingTraitFiles.Add(relPath);
                    continue;
                }

                foreach (Match match in matches)
                {
                    var categoryName = match.Groups[1].Value;
                    if (!validCategories.Contains(categoryName))
                    {
                        unknownCategoryRefs.Add($"{relPath}: TestCategories.{categoryName}");
                    }
                }
            }
        }

        missingTraitFiles.Should().BeEmpty(
            "every test file must declare [Trait(TestCategories.Key, TestCategories.*)] so layered scripts/test.ps1 filters never silently skip tests");
        unknownCategoryRefs.Should().BeEmpty(
            "every Category trait must reference a valid constant defined on TestCategories");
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
