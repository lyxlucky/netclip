using System.Runtime.CompilerServices;
using DiffEngine;

namespace NetClip.Tests.Snapshots;

public static class VerifyModuleInitializer
{
    [ModuleInitializer]
    public static void Initialize()
    {
        // Keep CI and local headless runs non-interactive
        DiffRunner.Disabled = true;

        Verifier.DerivePathInfo((_, projectDirectory, type, method) => new PathInfo(
            directory: Path.Combine(projectDirectory, "Snapshots", "Verified"),
            typeName: type.Name,
            methodName: method.Name));
    }
}
