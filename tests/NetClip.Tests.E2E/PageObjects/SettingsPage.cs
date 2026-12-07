using FlaUI.Core.AutomationElements;
using NetClip.Tests.E2E.Harness;

namespace NetClip.Tests.E2E.PageObjects;

internal sealed class SettingsPage
{
    public const string WindowAutomationId = "SettingsWindow";

    public Window Window { get; }

    public SettingsPage(Window window)
    {
        Window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public static SettingsPage WaitFor(NetClipAppSession session, TimeSpan? timeout = null)
        => new(session.WaitForWindowByAutomationId(WindowAutomationId, timeout));

    public void SetSettingsSearchQuery(string query) => Window.SetTextValue("Settings.SearchTextBox", query);

    public void SelectGeneralTab() => Window.InvokeButton("Settings.NavGeneral");

    public void SelectHotkeysTab() => Window.InvokeButton("Settings.NavHotkeys");

    public void SelectPrivacyTab() => Window.InvokeButton("Settings.NavPrivacy");

    public void SelectLanTab() => Window.InvokeButton("Settings.NavLan");

    public void SelectAppearanceTab() => Window.InvokeButton("Settings.NavAppearance");

    public void SelectStorageTab() => Window.InvokeButton("Settings.NavStorage");

    public void SelectOcrTab() => Window.InvokeButton("Settings.NavOcr");

    public void SelectLanguageByIndex(int index)
        => Window.SelectComboBoxByIndex("Settings.General.LanguageComboBox", index);

    public void ClickOpenAbout() => Window.InvokeButton("Settings.General.OpenAboutButton");

    public void ToggleStartMinimized(bool enabled)
        => Window.ToggleCheckBox("Settings.General.StartMinimizedSwitch", enabled);

    public void SelectDarkTheme() => Window.InvokeButton("Settings.Appearance.ThemeDarkButton");

    public void SelectLightTheme() => Window.InvokeButton("Settings.Appearance.ThemeLightButton");

    public void SelectSystemTheme() => Window.InvokeButton("Settings.Appearance.ThemeSystemButton");

    public void SelectOcrWindows() => Window.InvokeButton("Settings.Ocr.WindowsButton");

    public void SelectOcrBaidu() => Window.InvokeButton("Settings.Ocr.BaiduButton");

    public void SetBaiduCredentials(string apiKey, string secretKey)
    {
        Window.SetTextValue("Settings.Ocr.BaiduApiKeyTextBox", apiKey);
        Window.SetTextValue("Settings.Ocr.BaiduSecretKeyTextBox", secretKey);
    }

    public bool HasErrorStatusBanner()
    {
        try
        {
            var err = Window.FindFirstDescendant(cf => cf.ByAutomationId("Settings.StatusErrorText"));
            return err is not null && !(err.Properties.IsOffscreen.TryGetValue(out var off) && off);
        }
        catch
        {
            return false;
        }
    }

    public void SelectOcrTencent() => Window.InvokeButton("Settings.Ocr.TencentButton");

    public void SelectOcrAliyun() => Window.InvokeButton("Settings.Ocr.AliyunButton");

    public void ClickApply() => Window.InvokeButton("Settings.ApplyButton");

    public void ClickSaveAndClose() => Window.InvokeButton("Settings.SaveAndCloseButton");

    public void ClickCancel() => Window.InvokeButton("Settings.CancelButton");

    public void ClickDiscardAndClose() => Window.InvokeButton("Settings.DiscardAndCloseButton");

    public bool HasUnsavedChangesBadge()
    {
        try
        {
            var badge = Window.FindFirstDescendant(cf => cf.ByAutomationId("Settings.UnsavedBadgeText"));
            return badge is not null && !(badge.Properties.IsOffscreen.TryGetValue(out var off) && off);
        }
        catch
        {
            return false;
        }
    }
}
