using System.Runtime.CompilerServices;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.Tests;

internal static class LocalizationTestModuleInitializer
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        // Pin deterministic zh-CN locale for existing unit/integration tests regardless of CI host culture.
        Loc.ApplyLanguage(AppLanguage.ZhCn);
    }
}
