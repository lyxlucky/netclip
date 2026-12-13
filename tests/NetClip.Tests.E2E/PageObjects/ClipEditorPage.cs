using FlaUI.Core.AutomationElements;
using NetClip.Tests.E2E.Harness;

namespace NetClip.Tests.E2E.PageObjects;

internal sealed class ClipEditorPage
{
    public const string WindowAutomationId = "ClipEditorDialog";

    public Window Window { get; }

    public ClipEditorPage(Window window)
    {
        Window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public static ClipEditorPage WaitFor(NetClipAppSession session, TimeSpan? timeout = null)
        => new(session.WaitForWindowByAutomationId(WindowAutomationId, timeout));

    public void SetAlias(string alias) => Window.SetTextValue("ClipEditor.AliasTextBox", alias);

    public void SetContent(string content) => Window.SetTextValue("ClipEditor.ContentTextBox", content);

    public string GetContent() => Window.ReadTextValue("ClipEditor.ContentTextBox");

    public void SetNeverAutoDelete(bool enabled) => Window.ToggleCheckBox("ClipEditor.NeverAutoDeleteCheckBox", enabled);

    public void ClickRemoveEmptyLines() => Window.InvokeButton("ClipEditor.RemoveEmptyLinesButton");

    public void ClickFormatSqlOrJson()
    {
        Window.InvokeButton("ClipEditor.MoreFormatsButton");
        Window.InvokeButton("ClipEditor.FormatSqlButton");
    }

    public void ClickBase64()
    {
        Window.InvokeButton("ClipEditor.MoreFormatsButton");
        Window.InvokeButton("ClipEditor.Base64Button");
    }

    public void ClickSaveChanges() => Window.InvokeButton("ClipEditor.SaveChangesButton");

    public void ClickCancel() => Window.InvokeButton("ClipEditor.CancelButton");
}
