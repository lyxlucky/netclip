using AwesomeAssertions;
using NetClip.App.Services;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests;

[Trait(TestCategories.Key, TestCategories.Unit)]
public sealed class AppLaunchOptionsTests
{
    [Fact]
    public void Parse_NullOrEmptyArgs_WithoutEnvVars_ReturnsDefaults()
    {
        var parsed = AppLaunchOptions.Parse(null, _ => null);

        parsed.DataDirectoryOverride.Should().BeNull();
        parsed.InstanceId.Should().BeNull();
        parsed.StartMinimized.Should().BeFalse();
    }

    [Fact]
    public void Parse_EnvironmentVariables_AreHonoredAsDefaults()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "netclip-env-dir");
        var env = new Dictionary<string, string?>
        {
            [AppLaunchOptions.DataDirectoryEnvVar] = $"\"{tempRoot}\"",
            [AppLaunchOptions.InstanceIdEnvVar] = "e2e_worker-01"
        };

        var parsed = AppLaunchOptions.Parse([], key => env.TryGetValue(key, out var v) ? v : null);

        parsed.DataDirectoryOverride.Should().Be(Path.GetFullPath(tempRoot));
        parsed.InstanceId.Should().Be("e2e_worker-01");
        parsed.StartMinimized.Should().BeFalse();
    }

    [Fact]
    public void Parse_CommandLineArguments_OverrideEnvironmentVariables()
    {
        var envDir = Path.Combine(Path.GetTempPath(), "netclip-env");
        var cliDir = Path.Combine(Path.GetTempPath(), "netclip-cli");
        var env = new Dictionary<string, string?>
        {
            [AppLaunchOptions.DataDirectoryEnvVar] = envDir,
            [AppLaunchOptions.InstanceIdEnvVar] = "env-id"
        };

        var parsed = AppLaunchOptions.Parse(
            [" ", "--data-dir", cliDir, "--instance-id", "cli_id-2", "--minimized"],
            key => env.TryGetValue(key, out var v) ? v : null);

        parsed.DataDirectoryOverride.Should().Be(Path.GetFullPath(cliDir));
        parsed.InstanceId.Should().Be("cli_id-2");
        parsed.StartMinimized.Should().BeTrue();
    }

    [Fact]
    public void Parse_EqualsSyntaxAndSlashMinimized_WorksCleanly()
    {
        var cliDir = Path.Combine(Path.GetTempPath(), "netclip-eq");
        var parsed = AppLaunchOptions.Parse(
            [$"--data-dir={cliDir}", "--instance-id=run$@#42", "/minimized"],
            _ => null);

        parsed.DataDirectoryOverride.Should().Be(Path.GetFullPath(cliDir));
        parsed.InstanceId.Should().Be("run42");
        parsed.StartMinimized.Should().BeTrue();
    }

    [Fact]
    public void Parse_InvalidOrEmptyOverrides_IgnoreBadValuesSafely()
    {
        var parsed = AppLaunchOptions.Parse(
            ["--data-dir=", "--data-dir", "   ", "--instance-id=***", "--instance-id", "!!!"],
            _ => null);

        parsed.DataDirectoryOverride.Should().BeNull();
        parsed.InstanceId.Should().BeNull();
        parsed.StartMinimized.Should().BeFalse();
    }

    [Fact]
    public void SanitizeInstanceId_TruncatesAt64AndStripsUnsupportedChars()
    {
        var longInput = new string('a', 80) + "_-9";
        var sanitized = AppLaunchOptions.SanitizeInstanceId($"  {longInput}  ");

        sanitized.Should().HaveLength(64);
        sanitized.Should().Be(new string('a', 64));
        AppLaunchOptions.SanitizeInstanceId("   ").Should().BeNull();
        AppLaunchOptions.SanitizeInstanceId("$$$").Should().BeNull();
    }

    [Fact]
    public void ResolveStoragePaths_WithOverride_ReturnsIsolatedHierarchyIgnoringPortableFlag()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), $"netclip_base_{Guid.NewGuid():N}");
        var overrideDir = Path.Combine(Path.GetTempPath(), $"netclip_override_{Guid.NewGuid():N}");
        Directory.CreateDirectory(baseDir);
        try
        {
            File.WriteAllText(Path.Combine(baseDir, "portable.flag"), string.Empty);

            var options = new AppLaunchOptions(DataDirectoryOverride: overrideDir);
            var resolved = options.ResolveStoragePaths(appBaseDirectory: baseDir);

            resolved.IsPortableMode.Should().BeFalse();
            resolved.DataDirectory.Should().Be(Path.GetFullPath(overrideDir));
            resolved.DatabasePath.Should().Be(Path.Combine(Path.GetFullPath(overrideDir), "netclip.db"));
            resolved.ImagesDirectory.Should().Be(Path.Combine(Path.GetFullPath(overrideDir), "images"));
            resolved.LogsDirectory.Should().Be(Path.Combine(Path.GetFullPath(overrideDir), "logs"));
            resolved.UrlPreviewCacheDirectory.Should().Be(Path.Combine(Path.GetFullPath(overrideDir), "cache", "url_previews"));
            resolved.StoragePointerDirectory.Should().Be(Path.GetFullPath(overrideDir));
        }
        finally
        {
            try { Directory.Delete(baseDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ResolveStoragePaths_WithoutOverride_DelegatesToStandardResolver()
    {
        var tempStdDir = Path.Combine(Path.GetTempPath(), $"netclip_std_{Guid.NewGuid():N}");
        var baseDir = Path.Combine(Path.GetTempPath(), $"netclip_nobase_{Guid.NewGuid():N}");
        var options = new AppLaunchOptions();

        var resolved = options.ResolveStoragePaths(appBaseDirectory: baseDir, defaultDataDirectory: tempStdDir);

        resolved.IsPortableMode.Should().BeFalse();
        resolved.DataDirectory.Should().Be(tempStdDir);
        resolved.DatabasePath.Should().Be(Path.Combine(tempStdDir, "netclip.db"));
    }

    [Fact]
    public void SingleInstanceGuard_ResolveNamesAndCreate_IsolatesByInstanceId()
    {
        var defaultNames = SingleInstanceGuard.ResolveNames(null);
        defaultNames.MutexName.Should().Be(@"Local\NetClip_SingleInstance_Mutex_v1");
        defaultNames.EventName.Should().Be(@"Local\NetClip_ShowWindow_Event_v1");

        var scopedId = $"e2e_{Guid.NewGuid():N}";
        var scopedNames = SingleInstanceGuard.ResolveNames(scopedId);
        scopedNames.MutexName.Should().Be($@"Local\NetClip_SingleInstance_Mutex_v1_{scopedId}");
        scopedNames.EventName.Should().Be($@"Local\NetClip_ShowWindow_Event_v1_{scopedId}");

        using var primary = SingleInstanceGuard.Create(scopedId);
        primary.IsPrimaryInstance.Should().BeTrue();

        using var secondary = SingleInstanceGuard.Create(scopedId);
        secondary.IsPrimaryInstance.Should().BeFalse();
    }
}
