using System.Reflection;
using AwesomeAssertions;
using NetArchTest.Rules;
using NetClip.App;
using NetClip.Core.Models;
using NetClip.Infrastructure.Data;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Architecture;

[Trait(TestCategories.Key, TestCategories.Architecture)]
public sealed class LayerDependencyRulesTests
{
    private static readonly Assembly CoreAssembly = typeof(ClipboardEntry).Assembly;
    private static readonly Assembly InfrastructureAssembly = typeof(SqliteClipboardRepository).Assembly;
    private static readonly Assembly PlatformWindowsAssembly = typeof(WindowsClipboardMonitor).Assembly;
    private static readonly Assembly AppAssembly = typeof(App.App).Assembly;

    [Fact]
    public void Core_MustRemainPure_WithZeroDependencyOnOuterLayersOrFrameworks()
    {
        var result = Types.InAssembly(CoreAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "NetClip.Infrastructure",
                "NetClip.Platform.Windows",
                "NetClip.App",
                "Avalonia",
                "Microsoft.Data.Sqlite",
                "Serilog",
                "SkiaSharp",
                "CSharpMath")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "NetClip.Core must remain a pure domain layer. Violators: {0}",
            FormatFailingTypes(result));
    }

    [Fact]
    public void Infrastructure_MustNotDependOnAppOrWindowsPlatformOrAvalonia()
    {
        var result = Types.InAssembly(InfrastructureAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "NetClip.App",
                "NetClip.Platform.Windows",
                "Avalonia")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "NetClip.Infrastructure must stay independent from UI and Win32 platform assemblies. Violators: {0}",
            FormatFailingTypes(result));
    }

    [Fact]
    public void PlatformWindows_MustNotDependOnAppInfrastructureOrAvalonia()
    {
        var result = Types.InAssembly(PlatformWindowsAssembly)
            .ShouldNot()
            .HaveDependencyOnAny(
                "NetClip.App",
                "NetClip.Infrastructure",
                "Avalonia")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "NetClip.Platform.Windows should only depend on NetClip.Core. Violators: {0}",
            FormatFailingTypes(result));
    }

    [Fact]
    public void CoreAbstractions_Interfaces_MustFollowIPrefixConvention()
    {
        var result = Types.InAssembly(CoreAssembly)
            .That()
            .ResideInNamespace("NetClip.Core.Abstractions")
            .And()
            .AreInterfaces()
            .Should()
            .HaveNameStartingWith("I")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "Interfaces under NetClip.Core.Abstractions must start with 'I'. Violators: {0}",
            FormatFailingTypes(result));
    }

    [Fact]
    public void ViewModels_MustNotDirectlyDependOnViewsNamespace()
    {
        var result = Types.InAssembly(AppAssembly)
            .That()
            .ResideInNamespace("NetClip.App.ViewModels")
            .ShouldNot()
            .HaveDependencyOnAny("NetClip.App.Views")
            .GetResult();

        result.IsSuccessful.Should().BeTrue(
            "MVVM ViewModels must not depend on concrete Avalonia Views. Violators: {0}",
            FormatFailingTypes(result));
    }

    private static string FormatFailingTypes(NetArchTest.Rules.TestResult result)
        => result.FailingTypes is { Count: > 0 } types
            ? string.Join(", ", types.Select(t => t.FullName ?? t.Name))
            : "(none)";
}
