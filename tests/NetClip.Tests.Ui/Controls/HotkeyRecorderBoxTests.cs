using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using AwesomeAssertions;
using NetClip.App.Controls;
using NetClip.TestKit.Traits;
using Xunit;

namespace NetClip.Tests.Ui.Controls;

[Trait(TestCategories.Key, TestCategories.Ui)]
public sealed class HotkeyRecorderBoxTests
{
    [AvaloniaFact]
    public void ClickToRecord_CapturesModifierCombo_EscCancels_AndBackspaceClears()
    {
        var recorder = new HotkeyRecorderBox
        {
            Gesture = "Ctrl+Alt+V",
            AllowClear = true,
            Width = 260,
            Height = 44
        };

        string? committedGesture = null;
        recorder.GestureCommitted += (_, g) => committedGesture = g;

        var window = new Window
        {
            Width = 360,
            Height = 140,
            Content = recorder
        };

        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame().Should().NotBeNull();

        try
        {
            // Click inside control to enter recording mode
            var center = new Avalonia.Point(window.Width / 2, window.Height / 2);
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            recorder.IsRecording.Should().BeTrue();
            HotkeyRecorderBox.IsAnyRecording.Should().BeTrue();

            // Press Escape -> cancels recording without changing existing gesture
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            recorder.IsRecording.Should().BeFalse();
            HotkeyRecorderBox.IsAnyRecording.Should().BeFalse();
            recorder.Gesture.Should().Be("Ctrl+Alt+V");

            // Re-enter recording mode and capture Ctrl+Shift+K
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            recorder.IsRecording.Should().BeTrue();

            window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control | RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();

            recorder.IsRecording.Should().BeFalse();
            recorder.Gesture.Should().Be("Ctrl+Shift+K");
            committedGesture.Should().Be("Ctrl+Shift+K");

            // Re-enter recording mode and press Backspace to clear
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            window.KeyPressQwerty(PhysicalKey.Backspace, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            recorder.IsRecording.Should().BeFalse();
            recorder.Gesture.Should().BeEmpty();
            committedGesture.Should().BeEmpty();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void ConflictAndActiveVisualProperties_RenderWithoutErrors()
    {
        var recorder = new HotkeyRecorderBox
        {
            Gesture = "Ctrl+Alt+V",
            IsConflict = true,
            IsActive = false,
            StatusText = "热键冲突",
            Width = 260
        };

        var window = new Window { Width = 360, Height = 120, Content = recorder };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            window.CaptureRenderedFrame().Should().NotBeNull();
            recorder.IsConflict = false;
            recorder.IsActive = true;
            recorder.StatusText = "已激活";
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame().Should().NotBeNull();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
