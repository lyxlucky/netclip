using CommunityToolkit.Mvvm.Input;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

/// <summary>
/// Search query validation, mode toggles, and window-hide reset behavior for MainWindowViewModel.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private bool _suppressNextSearchDebounce;

    /// <summary>
    /// Clears active search text when the hosting window is hidden to tray/background,
    /// cancelling any pending debounced search and immediately refreshing back to full results.
    /// </summary>
    public void ClearSearchOnHide()
    {
        if (_disposed || string.IsNullOrEmpty(SearchText))
        {
            return;
        }

        _suppressNextSearchDebounce = true;
        try
        {
            SearchText = string.Empty;
        }
        finally
        {
            _suppressNextSearchDebounce = false;
        }
    }

    private void UpdateRegexValidation()
    {
        var parsed = QueryPrefixParser.Parse(SearchText, SearchMatchMode);
        if (parsed.MatchMode == SearchMatchMode.Regex && !string.IsNullOrWhiteSpace(parsed.SearchText))
        {
            var valid = SearchHighlightMatcher.TryValidateRegex(parsed.SearchText.Trim(), out var error);
            HasInvalidRegex = !valid;
            RegexErrorMessage = valid
                ? string.Empty
                : Loc.F(LKeys.MainVm_RegexSyntaxError, error ?? Loc.T(LKeys.MainVm_RegexSyntaxFallback));
        }
        else
        {
            HasInvalidRegex = false;
            RegexErrorMessage = string.Empty;
        }
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void ToggleWildcardSearch()
    {
        SearchMatchMode = SearchMatchMode == SearchMatchMode.Wildcard
            ? SearchMatchMode.Contains
            : SearchMatchMode.Wildcard;
        ShowTransientStatus(IsWildcardSearch
            ? Loc.T(LKeys.MainVm_WildcardEnabled)
            : Loc.T(LKeys.MainVm_StandardSearch));
    }

    [RelayCommand]
    private void ToggleRegexSearch()
    {
        SearchMatchMode = SearchMatchMode == SearchMatchMode.Regex
            ? SearchMatchMode.Contains
            : SearchMatchMode.Regex;
        ShowTransientStatus(IsRegexSearch
            ? Loc.T(LKeys.MainVm_RegexEnabled)
            : Loc.T(LKeys.MainVm_StandardSearch));
    }
}
