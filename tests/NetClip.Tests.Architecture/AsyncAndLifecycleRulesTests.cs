using System.Reflection;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using NetClip.Core.Models;
using NetClip.Infrastructure.Data;
using NetClip.Platform.Windows;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Architecture;

[Trait(TestCategories.Key, TestCategories.Architecture)]
public sealed class AsyncAndLifecycleRulesTests
{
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
}
