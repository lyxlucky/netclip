using System.Globalization;
using System.Runtime.CompilerServices;
using NetClip.Core.Localization;
using NetClip.Core.Models;

namespace NetClip.Tests;

internal static class LocalizationTestModuleInitializer
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        // Pin deterministic zh-CN culture AND Auto-resolution override for existing unit/integration tests
        // regardless of CI host culture (e.g. en-US on GitHub Actions windows-latest), so saving default
        // AppSettings (Language = AppLanguage.Auto) never flips the process-wide locale to English mid-run.
        var zhCn = CultureInfo.GetCultureInfo("zh-CN");
        CultureInfo.DefaultThreadCurrentCulture = zhCn;
        CultureInfo.DefaultThreadCurrentUICulture = zhCn;
        CultureInfo.CurrentCulture = zhCn;
        CultureInfo.CurrentUICulture = zhCn;

        Loc.Service.DefaultSystemCultureOverride = zhCn;
        Loc.ApplyLanguage(AppLanguage.ZhCn);
    }
}
