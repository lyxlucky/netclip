using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;
using FlaUI.Core.WindowsAPI;

namespace NetClip.Tests.E2E.Harness;

/// <summary>
/// Deterministic UIA3 interaction helpers tuned for Avalonia 12 desktop controls.
/// </summary>
internal static class FlaUiExtensions
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(100);

    public static AutomationElement WaitById(
        this AutomationElement root,
        string automationId,
        TimeSpan? timeout = null,
        bool requireNotOffscreen = false)
    {
        var effectiveTimeout = timeout ?? DefaultTimeout;
        var result = Retry.WhileNull(
            () =>
            {
                try
                {
                    var el = root.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
                    if (el is null)
                    {
                        return null;
                    }

                    if (requireNotOffscreen && el.Properties.IsOffscreen.TryGetValue(out var isOffscreen) && isOffscreen)
                    {
                        return null;
                    }

                    return el;
                }
                catch
                {
                    return null;
                }
            },
            timeout: effectiveTimeout,
            interval: DefaultPollInterval);

        if (result.Result is null)
        {
            var diagNote = NetClipAppSession.TryCaptureActiveDiagnostics($"WaitById_{automationId}");
            var suffix = string.IsNullOrWhiteSpace(diagNote) ? string.Empty : $" {diagNote}";
            throw new TimeoutException(
                $"Timed out after {effectiveTimeout.TotalSeconds:F1}s waiting for element AutomationId='{automationId}' under '{SafeDescribe(root)}'.{suffix}");
        }

        return result.Result;
    }

    public static bool WaitUntil(
        Func<bool> predicate,
        TimeSpan? timeout = null,
        TimeSpan? interval = null)
    {
        var result = Retry.WhileFalse(
            () =>
            {
                try
                {
                    return predicate();
                }
                catch
                {
                    return false;
                }
            },
            timeout: timeout ?? DefaultTimeout,
            interval: interval ?? DefaultPollInterval);

        return result.Success;
    }

    public static void InvokeButton(this AutomationElement root, string automationId, TimeSpan? timeout = null)
    {
        var element = root.WaitById(automationId, timeout);
        InvokeElement(element);
    }

    public static void InvokeElement(this AutomationElement element)
    {
        if (element.Patterns.Invoke.TryGetPattern(out var invokePattern))
        {
            invokePattern.Invoke();
            return;
        }

        element.AsButton().Click();
    }

    public static void ToggleCheckBox(this AutomationElement root, string automationId, bool desiredChecked, TimeSpan? timeout = null)
    {
        var element = root.WaitById(automationId, timeout);
        if (element.Patterns.Toggle.TryGetPattern(out var togglePattern))
        {
            var current = togglePattern.ToggleState.Value == ToggleState.On;
            if (current != desiredChecked)
            {
                togglePattern.Toggle();
            }

            return;
        }

        var checkBox = element.AsCheckBox();
        if ((checkBox.IsChecked == true) != desiredChecked)
        {
            checkBox.Toggle();
        }
    }

    public static bool IsToggleOn(this AutomationElement root, string automationId, TimeSpan? timeout = null)
    {
        var element = root.WaitById(automationId, timeout);
        if (element.Patterns.Toggle.TryGetPattern(out var togglePattern))
        {
            return togglePattern.ToggleState.Value == ToggleState.On;
        }

        return element.AsCheckBox().IsChecked == true;
    }

    public static void SetTextValue(this AutomationElement root, string automationId, string text, TimeSpan? timeout = null)
    {
        var element = root.WaitById(automationId, timeout);
        if (element.Patterns.Value.TryGetPattern(out var valuePattern) && !valuePattern.IsReadOnly.Value)
        {
            element.Focus();
            valuePattern.SetValue(text);

            // Verify Avalonia TextBox reflected the value; fall back to keyboard input if needed.
            if (string.Equals(valuePattern.Value.ValueOrDefault, text, StringComparison.Ordinal))
            {
                return;
            }
        }

        element.Focus();
        using (Keyboard.Pressing(VirtualKeyShort.CONTROL))
        {
            Keyboard.Type(VirtualKeyShort.KEY_A);
        }

        Keyboard.Type(VirtualKeyShort.BACK);
        if (!string.IsNullOrEmpty(text))
        {
            Keyboard.Type(text);
        }
    }

    public static string ReadTextValue(this AutomationElement root, string automationId, TimeSpan? timeout = null)
    {
        var element = root.WaitById(automationId, timeout);
        if (element.Patterns.Value.TryGetPattern(out var valuePattern))
        {
            return valuePattern.Value.ValueOrDefault ?? string.Empty;
        }

        return element.Name ?? string.Empty;
    }

    public static void SelectComboBoxByIndex(this AutomationElement root, string automationId, int targetIndex, TimeSpan? timeout = null)
    {
        var element = root.WaitById(automationId, timeout);
        var combo = element.AsComboBox();
        combo.Expand();

        // Wait briefly for Avalonia popup items to materialize in the UIA tree
        WaitUntil(() => combo.Items.Length > targetIndex, TimeSpan.FromSeconds(5));
        if (combo.Items.Length > targetIndex)
        {
            var item = combo.Items[targetIndex];
            if (item.Patterns.SelectionItem.TryGetPattern(out var selectionPattern))
            {
                selectionPattern.Select();
            }
            else
            {
                item.Click();
            }

            try
            {
                if (combo.ExpandCollapseState == ExpandCollapseState.Expanded)
                {
                    combo.Collapse();
                }
            }
            catch
            {
            }

            return;
        }

        // Fallback: keyboard selection when popup is hosted in a separate top-level window
        combo.Focus();
        Keyboard.Type(VirtualKeyShort.HOME);
        for (var i = 0; i < targetIndex; i++)
        {
            Keyboard.Type(VirtualKeyShort.DOWN);
        }

        Keyboard.Type(VirtualKeyShort.RETURN);
    }

    public static string SafeDescribe(AutomationElement element)
    {
        try
        {
            var id = element.Properties.AutomationId.ValueOrDefault ?? "";
            var name = element.Properties.Name.ValueOrDefault ?? "";
            var ct = element.Properties.ControlType.ValueOrDefault.ToString();
            return $"{ct}[Id='{id}', Name='{name}']";
        }
        catch
        {
            return "<unavailable>";
        }
    }
}
