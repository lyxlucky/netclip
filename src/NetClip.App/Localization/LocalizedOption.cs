using CommunityToolkit.Mvvm.ComponentModel;
using NetClip.Core.Localization;

namespace NetClip.App.Localization;

/// <summary>
/// Stable-identity ComboBox option whose displayed <see cref="Label"/> updates in place
/// on language hot-switch without replacing the ItemsSource collection or resetting SelectedIndex.
/// </summary>
public sealed class LocalizedOption : ObservableObject
{
    public string Key { get; }
    public string? Literal { get; }

    public LocalizedOption(string key, string? literal = null)
    {
        Key = key;
        Literal = literal;
    }

    public static LocalizedOption FromLiteral(string literal) => new(string.Empty, literal);

    public string Label => string.IsNullOrEmpty(Key) ? (Literal ?? string.Empty) : Loc.T(Key);

    public void Refresh() => OnPropertyChanged(nameof(Label));

    public static void RefreshAll(params IEnumerable<LocalizedOption>[] groups)
    {
        foreach (var group in groups)
        {
            foreach (var item in group)
            {
                item.Refresh();
            }
        }
    }

    public override string ToString() => Label;
}
