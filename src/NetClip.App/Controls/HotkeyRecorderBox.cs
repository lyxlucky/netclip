using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using NetClip.App.Localization;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.Controls;

/// <summary>
/// Interactive Liquid Glass hotkey recorder capsule.
/// Click to enter recording mode, press any Modifier + Key combo to capture and normalize,
/// press Esc to cancel, or press Backspace/Delete (or click the inline clear button) to clear.
/// Supports real-time active / conflict status presentation.
/// </summary>
public sealed class HotkeyRecorderBox : UserControl
{
    private static int _activeRecordingCount;

    public static bool IsAnyRecording => Volatile.Read(ref _activeRecordingCount) > 0;

    public static readonly StyledProperty<string?> GestureProperty =
        AvaloniaProperty.Register<HotkeyRecorderBox, string?>(
            nameof(Gesture),
            defaultValue: string.Empty,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<string> PlaceholderProperty =
        AvaloniaProperty.Register<HotkeyRecorderBox, string>(
            nameof(Placeholder),
            defaultValue: string.Empty);

    public static readonly StyledProperty<string?> StatusTextProperty =
        AvaloniaProperty.Register<HotkeyRecorderBox, string?>(nameof(StatusText));

    public static readonly StyledProperty<bool> IsConflictProperty =
        AvaloniaProperty.Register<HotkeyRecorderBox, bool>(nameof(IsConflict));

    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<HotkeyRecorderBox, bool>(nameof(IsActive));

    public static readonly StyledProperty<bool> AllowClearProperty =
        AvaloniaProperty.Register<HotkeyRecorderBox, bool>(nameof(AllowClear), defaultValue: true);

    public static readonly StyledProperty<bool> AllowWinKeyModifierProperty =
        AvaloniaProperty.Register<HotkeyRecorderBox, bool>(nameof(AllowWinKeyModifier), defaultValue: true);

    public static readonly StyledProperty<ICommand?> GestureCommittedCommandProperty =
        AvaloniaProperty.Register<HotkeyRecorderBox, ICommand?>(nameof(GestureCommittedCommand));

    public string? Gesture
    {
        get => GetValue(GestureProperty);
        set => SetValue(GestureProperty, value);
    }

    public string Placeholder
    {
        get => GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    public string? StatusText
    {
        get => GetValue(StatusTextProperty);
        set => SetValue(StatusTextProperty, value);
    }

    public bool IsConflict
    {
        get => GetValue(IsConflictProperty);
        set => SetValue(IsConflictProperty, value);
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public bool AllowClear
    {
        get => GetValue(AllowClearProperty);
        set => SetValue(AllowClearProperty, value);
    }

    public bool AllowWinKeyModifier
    {
        get => GetValue(AllowWinKeyModifierProperty);
        set => SetValue(AllowWinKeyModifierProperty, value);
    }

    public ICommand? GestureCommittedCommand
    {
        get => GetValue(GestureCommittedCommandProperty);
        set => SetValue(GestureCommittedCommandProperty, value);
    }

    public bool IsRecording { get; private set; }

    public event EventHandler<string>? GestureCommitted;

    private readonly Border _capsuleBorder;
    private readonly Ellipse _statusDot;
    private readonly TextBlock _gestureText;
    private readonly Button _clearButton;
    private readonly TextBlock _statusLabel;
    private string? _transientHintKey;

    static HotkeyRecorderBox()
    {
        GestureProperty.Changed.AddClassHandler<HotkeyRecorderBox>((x, _) => x.RefreshVisualState());
        PlaceholderProperty.Changed.AddClassHandler<HotkeyRecorderBox>((x, _) => x.RefreshVisualState());
        StatusTextProperty.Changed.AddClassHandler<HotkeyRecorderBox>((x, _) => x.RefreshVisualState());
        IsConflictProperty.Changed.AddClassHandler<HotkeyRecorderBox>((x, _) => x.RefreshVisualState());
        IsActiveProperty.Changed.AddClassHandler<HotkeyRecorderBox>((x, _) => x.RefreshVisualState());
        AllowClearProperty.Changed.AddClassHandler<HotkeyRecorderBox>((x, _) => x.RefreshVisualState());
    }

    public HotkeyRecorderBox()
    {
        Focusable = true;
        HorizontalAlignment = HorizontalAlignment.Stretch;

        _statusDot = new Ellipse
        {
            Width = 7,
            Height = 7,
            VerticalAlignment = VerticalAlignment.Center
        };

        _gestureText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        _gestureText.Bind(TextBlock.FontFamilyProperty, this.GetResourceObservable("MonoFontFamily"));

        var clearIcon = new TextBlock
        {
            Text = "×",
            FontSize = 13,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _clearButton = new Button
        {
            Content = clearIcon,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 0),
            MinWidth = 18,
            MinHeight = 18,
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center
        };
        _clearButton.Bind(ToolTip.TipProperty, UiLoc.Bind(LKeys.HotkeyRecorder_ClearTooltip));
        _clearButton.Click += OnClearButtonClick;

        var innerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 7
        };
        Grid.SetColumn(_statusDot, 0);
        Grid.SetColumn(_gestureText, 1);
        Grid.SetColumn(_clearButton, 2);
        innerGrid.Children.Add(_statusDot);
        innerGrid.Children.Add(_gestureText);
        innerGrid.Children.Add(_clearButton);

        _capsuleBorder = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 5, 8, 5),
            MinHeight = 30,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = innerGrid
        };
        _capsuleBorder.PointerPressed += OnCapsulePointerPressed;

        _statusLabel = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false
        };

        var rootGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(_statusLabel, 0);
        Grid.SetColumn(_capsuleBorder, 1);
        rootGrid.Children.Add(_statusLabel);
        rootGrid.Children.Add(_capsuleBorder);

        Content = rootGrid;

        AddHandler(KeyDownEvent, OnRecorderKeyDown, RoutingStrategies.Tunnel);
        LostFocus += (_, _) => StopRecording();
        AttachedToVisualTree += (_, _) =>
        {
            Loc.LanguageChanged += OnLanguageChanged;
            RefreshVisualState();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            Loc.LanguageChanged -= OnLanguageChanged;
            StopRecording();
        };
        ActualThemeVariantChanged += (_, _) => RefreshVisualState();

        RefreshVisualState();
    }

    private void OnLanguageChanged(object? sender, AppLanguage _)
        => UiLoc.DispatchToUi(RefreshVisualState);

    private void OnCapsulePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_capsuleBorder).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.Source is Visual v && IsDescendantOf(v, _clearButton))
        {
            return;
        }

        StartRecording();
        e.Handled = true;
    }

    private void OnClearButtonClick(object? sender, RoutedEventArgs e)
    {
        StopRecording();
        CommitGesture(string.Empty);
        e.Handled = true;
    }

    private void StartRecording()
    {
        if (!IsRecording)
        {
            IsRecording = true;
            _transientHintKey = null;
            Interlocked.Increment(ref _activeRecordingCount);
        }

        Focus();
        RefreshVisualState();
    }

    private void StopRecording()
    {
        if (!IsRecording)
        {
            return;
        }

        IsRecording = false;
        _transientHintKey = null;
        if (Interlocked.Decrement(ref _activeRecordingCount) < 0)
        {
            Interlocked.Exchange(ref _activeRecordingCount, 0);
        }

        RefreshVisualState();
    }

    private void OnRecorderKeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsRecording)
        {
            if (e.Key is Key.Enter or Key.Space)
            {
                StartRecording();
                e.Handled = true;
            }

            return;
        }

        e.Handled = true;

        if (e.Key == Key.Escape)
        {
            StopRecording();
            return;
        }

        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Back or Key.Delete)
        {
            if (AllowClear)
            {
                StopRecording();
                CommitGesture(string.Empty);
            }

            return;
        }

        if (IsModifierOnlyKey(e.Key))
        {
            return;
        }

        if (!TryBuildGestureFromKey(e.Key, e.KeyModifiers, out var hotkeyMods, out _, out var formatted))
        {
            _transientHintKey = e.KeyModifiers == KeyModifiers.None
                ? LKeys.HotkeyRecorder_NeedModifier
                : LKeys.HotkeyRecorder_UnsupportedKey;
            RefreshVisualState();
            return;
        }

        if (hotkeyMods.HasFlag(HotkeyModifiers.Win) && !AllowWinKeyModifier)
        {
            _transientHintKey = LKeys.HotkeyRecorder_WinKeyDisabled;
            RefreshVisualState();
            return;
        }

        StopRecording();
        CommitGesture(formatted);
    }

    private void CommitGesture(string normalizedGesture)
    {
        Gesture = normalizedGesture;
        GestureCommitted?.Invoke(this, normalizedGesture);
        if (GestureCommittedCommand?.CanExecute(normalizedGesture) == true)
        {
            GestureCommittedCommand.Execute(normalizedGesture);
        }

        RefreshVisualState();
    }

    private void RefreshVisualState()
    {
        var hasGesture = !string.IsNullOrWhiteSpace(Gesture);
        var effectivePlaceholder = string.IsNullOrWhiteSpace(Placeholder)
            ? Loc.T(LKeys.HotkeyRecorder_Placeholder)
            : Placeholder;

        if (IsRecording)
        {
            _capsuleBorder.Background = ResolveBrush("AccentSoftBrush", Brushes.CornflowerBlue);
            _capsuleBorder.BorderBrush = ResolveBrush("AccentBrush", Brushes.DodgerBlue);
            _capsuleBorder.BorderThickness = new Thickness(1.5);
            _statusDot.IsVisible = true;
            _statusDot.Fill = ResolveBrush("AccentBrush", Brushes.DodgerBlue);
            _gestureText.Text = _transientHintKey is not null ? Loc.T(_transientHintKey) : Loc.T(LKeys.HotkeyRecorder_PressKeys);
            _gestureText.Foreground = ResolveBrush("AccentBrush", Brushes.DodgerBlue);
            _clearButton.IsVisible = false;
        }
        else if (IsConflict)
        {
            _capsuleBorder.Background = ResolveBrush("DangerSoftBrush", Brushes.MistyRose);
            _capsuleBorder.BorderBrush = ResolveBrush("DangerBrush", Brushes.Crimson);
            _capsuleBorder.BorderThickness = new Thickness(1.4);
            _statusDot.IsVisible = true;
            _statusDot.Fill = ResolveBrush("DangerBrush", Brushes.Crimson);
            _gestureText.Text = hasGesture ? FormatDisplayGesture(Gesture!) : effectivePlaceholder;
            _gestureText.Foreground = ResolveBrush("OnDangerSoftBrush", Brushes.DarkRed);
            _clearButton.IsVisible = AllowClear && hasGesture;
        }
        else if (hasGesture)
        {
            _capsuleBorder.Background = ResolveBrush("SurfaceInputBrush", Brushes.White);
            _capsuleBorder.BorderBrush = IsActive
                ? ResolveBrush("SuccessBrush", Brushes.SeaGreen)
                : ResolveBrush("OutlineSubtleBrush", Brushes.Gray);
            _capsuleBorder.BorderThickness = new Thickness(1.2);
            _statusDot.IsVisible = IsActive;
            _statusDot.Fill = ResolveBrush("SuccessBrush", Brushes.SeaGreen);
            _gestureText.Text = FormatDisplayGesture(Gesture!);
            _gestureText.Foreground = ResolveBrush("PrimaryTextBrush", Brushes.Black);
            _clearButton.IsVisible = AllowClear;
        }
        else
        {
            _capsuleBorder.Background = ResolveBrush("InputSurfaceBrush", Brushes.Transparent);
            _capsuleBorder.BorderBrush = ResolveBrush("OutlineVariantBrush", Brushes.Gray);
            _capsuleBorder.BorderThickness = new Thickness(1);
            _statusDot.IsVisible = false;
            _gestureText.Text = effectivePlaceholder;
            _gestureText.Foreground = ResolveBrush("MutedTextBrush", Brushes.Gray);
            _clearButton.IsVisible = false;
        }

        _clearButton.Foreground = ResolveBrush("MutedTextBrush", Brushes.Gray);

        var status = IsRecording ? Loc.T(LKeys.HotkeyRecorder_RecordingHint) : StatusText;
        _statusLabel.IsVisible = !string.IsNullOrWhiteSpace(status);
        _statusLabel.Text = status ?? string.Empty;
        _statusLabel.Foreground = IsRecording
            ? ResolveBrush("AccentBrush", Brushes.DodgerBlue)
            : (IsConflict
                ? ResolveBrush("DangerBrush", Brushes.Crimson)
                : (IsActive && hasGesture
                    ? ResolveBrush("SuccessBrush", Brushes.SeaGreen)
                    : ResolveBrush("MutedTextBrush", Brushes.Gray)));
    }

    private IBrush ResolveBrush(string key, IBrush fallback)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush)
        {
            return brush;
        }

        return fallback;
    }

    private static bool IsDescendantOf(Visual node, Visual ancestor)
    {
        Visual? current = node;
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = current.Parent as Visual;
        }

        return false;
    }

    public static bool IsModifierOnlyKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System or Key.None;

    public static bool TryBuildGestureFromKey(
        Key key,
        KeyModifiers modifiers,
        out HotkeyModifiers hotkeyModifiers,
        out string normalizedKey,
        out string formattedGesture)
        => TryBuildGestureFromKey(key, modifiers, allowSingleKey: false, out hotkeyModifiers, out normalizedKey, out formattedGesture);

    public static bool TryBuildGestureFromKey(
        Key key,
        KeyModifiers modifiers,
        bool allowSingleKey,
        out HotkeyModifiers hotkeyModifiers,
        out string normalizedKey,
        out string formattedGesture)
    {
        hotkeyModifiers = HotkeyModifiers.None;
        normalizedKey = string.Empty;
        formattedGesture = string.Empty;

        if (IsModifierOnlyKey(key))
        {
            return false;
        }

        if (modifiers.HasFlag(KeyModifiers.Control)) hotkeyModifiers |= HotkeyModifiers.Control;
        if (modifiers.HasFlag(KeyModifiers.Alt)) hotkeyModifiers |= HotkeyModifiers.Alt;
        if (modifiers.HasFlag(KeyModifiers.Shift)) hotkeyModifiers |= HotkeyModifiers.Shift;
        if (modifiers.HasFlag(KeyModifiers.Meta)) hotkeyModifiers |= HotkeyModifiers.Win;

        if (!TryMapKey(key, out normalizedKey))
        {
            return false;
        }

        if (hotkeyModifiers == HotkeyModifiers.None)
        {
            if (!allowSingleKey)
            {
                return false;
            }

            formattedGesture = normalizedKey;
            return true;
        }

        formattedGesture = HotkeyParser.FormatGesture(hotkeyModifiers, normalizedKey);
        return !string.IsNullOrWhiteSpace(formattedGesture);
    }

    public static bool TryMapKey(Key key, out string normalizedKey)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            normalizedKey = ((char)('A' + (key - Key.A))).ToString();
            return true;
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            normalizedKey = ((char)('0' + (key - Key.D0))).ToString();
            return true;
        }

        if (key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            normalizedKey = ((char)('0' + (key - Key.NumPad0))).ToString();
            return true;
        }

        if (key is >= Key.F1 and <= Key.F24)
        {
            normalizedKey = $"F{(int)(key - Key.F1) + 1}";
            return true;
        }

        normalizedKey = key switch
        {
            Key.Space => "Space",
            Key.Enter => "Enter",
            Key.Tab => "Tab",
            Key.Insert => "Insert",
            Key.Delete => "Delete",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Left => "Left",
            Key.Up => "Up",
            Key.Right => "Right",
            Key.Down => "Down",
            Key.OemTilde => "~",
            Key.OemMinus or Key.Subtract => "-",
            Key.OemPlus or Key.Add => "=",
            Key.OemOpenBrackets => "[",
            Key.OemCloseBrackets => "]",
            Key.OemSemicolon => ";",
            Key.OemQuotes => "'",
            Key.OemComma => ",",
            Key.OemPeriod => ".",
            Key.OemQuestion => "/",
            Key.OemPipe => "\\",
            _ => string.Empty
        };

        return !string.IsNullOrEmpty(normalizedKey);
    }

    public static string FormatDisplayGesture(string gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture))
        {
            return string.Empty;
        }

        return string.Join(
            " + ",
            gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
}
