using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetClip.App.Localization;
using NetClip.App.Services;
using NetClip.App.Services.Latex;
using NetClip.Core.Abstractions;
using NetClip.Core.Localization;
using NetClip.Core.Models;
using NetClip.Core.Services;

namespace NetClip.App.ViewModels;

/// <summary>
/// ViewModel for ClipEditorDialog (Screen 04/12) supporting both Edit existing clip and Create new clip.
/// </summary>
public sealed partial class ClipEditorViewModel : ObservableObject, IDisposable
{
    private readonly IClipboardHistoryService _historyService;
    private bool _disposed;

    public event EventHandler<ClipboardEntry?>? Completed;
    public event EventHandler? Cancelled;

    public long? EditingEntryId { get; }
    private readonly ClipboardContentType _editingContentType;
    public bool IsCreateMode => !EditingEntryId.HasValue;
    public bool IsTextEditable => IsCreateMode || _editingContentType == ClipboardContentType.Text;
    public string DialogTitle => IsCreateMode
        ? Loc.T(LKeys.Editor_TitleCreate)
        : Loc.T(LKeys.Editor_TitleEdit);

    [ObservableProperty] private string _aliasText = string.Empty;
    [ObservableProperty] private string _quickKeyGesture = string.Empty;
    [ObservableProperty] private bool _isPinned;
    [ObservableProperty] private bool _neverAutoDelete;
    [ObservableProperty] private ClipGroupViewModel? _selectedGroup;
    [ObservableProperty] private bool _isAddingGroup;
    [ObservableProperty] private string _newGroupName = string.Empty;
    [ObservableProperty] private string _statusNote = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CharCountLabel))]
    [NotifyPropertyChangedFor(nameof(HasDetectedLatex))]
    [NotifyPropertyChangedFor(nameof(EditorLatexExpression))]
    [NotifyPropertyChangedFor(nameof(EditorLatexIsDisplayMode))]
    private string _contentText = string.Empty;

    [ObservableProperty]
    private bool _isLatexPreviewVisible;

    public string CharCountLabel => Loc.F(LKeys.Editor_CharCount, ContentText.Length.ToString("N0"));
    public AsyncLatexRenderCache LatexRenderCache { get; }
    public double LatexFontSize => Math.Clamp(_historyService.CurrentSettings.LatexDefaultFontSize, 12, 36);
    public bool AllowWinKeyModifier => _historyService.CurrentSettings.AllowWinKeyModifier;

    public bool HasDetectedLatex
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ContentText)) return false;
            return LatexFormulaDetector.Analyze(ContentText, _historyService.CurrentSettings.AutoDetectBareLatex).HasLatex;
        }
    }

    public string EditorLatexExpression
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ContentText)) return string.Empty;
            var det = LatexFormulaDetector.Analyze(ContentText, _historyService.CurrentSettings.AutoDetectBareLatex);
            var seg = det.Segments.FirstOrDefault(s => s.IsFormula);
            return seg?.NormalizedFormula ?? LatexNormalizer.StripDelimiters(ContentText);
        }
    }

    public bool EditorLatexIsDisplayMode
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ContentText)) return true;
            var det = LatexFormulaDetector.Analyze(ContentText, _historyService.CurrentSettings.AutoDetectBareLatex);
            var seg = det.Segments.FirstOrDefault(s => s.IsFormula);
            return seg?.IsDisplayMode ?? true;
        }
    }

    public ObservableCollection<ClipGroupViewModel> AvailableGroups { get; } = new();

    public ClipEditorViewModel(
        IClipboardHistoryService historyService,
        IReadOnlyList<ClipGroup> groups,
        ClipboardEntry? entryToEdit = null,
        AsyncLatexRenderCache? latexRenderCache = null)
    {
        _historyService = historyService;
        LatexRenderCache = latexRenderCache ?? AsyncLatexRenderCache.Shared;
        EditingEntryId = entryToEdit?.Id;
        _editingContentType = entryToEdit?.ContentType ?? ClipboardContentType.Text;

        AvailableGroups.Add(new ClipGroupViewModel(new ClipGroup { Id = 0, Name = Loc.T(LKeys.Editor_Ungrouped) }));
        foreach (var g in groups)
        {
            AvailableGroups.Add(new ClipGroupViewModel(g));
        }

        if (entryToEdit is not null)
        {
            AliasText = entryToEdit.Alias ?? string.Empty;
            QuickKeyGesture = entryToEdit.HotkeyGesture ?? string.Empty;
            IsPinned = entryToEdit.IsPinned;
            NeverAutoDelete = entryToEdit.NeverAutoDelete;
            ContentText = entryToEdit.TextContent ?? entryToEdit.PreviewText;
            if (IsTextEditable &&
                _historyService.CurrentSettings.EnableLatexPreview &&
                (entryToEdit.SemanticKind == SemanticClipKind.Latex || HasDetectedLatex))
            {
                IsLatexPreviewVisible = true;
            }
            if (!IsTextEditable)
            {
                StatusNote = Loc.T(LKeys.Editor_ReadOnlyNonTextHint);
            }
            SelectedGroup = AvailableGroups.FirstOrDefault(g => g.Id == (entryToEdit.GroupId ?? 0)) ?? AvailableGroups[0];
        }
        else
        {
            SelectedGroup = AvailableGroups[0];
        }

        Loc.LanguageChanged += OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, AppLanguage e)
    {
        UiLoc.DispatchToUi(() =>
        {
            if (_disposed) return;
            if (AvailableGroups.Count > 0 && AvailableGroups[0].Id == 0)
            {
                var wasUngroupedSelected = SelectedGroup?.Id == 0;
                AvailableGroups[0] = new ClipGroupViewModel(new ClipGroup { Id = 0, Name = Loc.T(LKeys.Editor_Ungrouped) });
                if (wasUngroupedSelected)
                {
                    SelectedGroup = AvailableGroups[0];
                }
            }

            OnPropertyChanged(nameof(DialogTitle));
            OnPropertyChanged(nameof(CharCountLabel));
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Loc.LanguageChanged -= OnLanguageChanged;
    }

    [RelayCommand]
    private void ToggleLatexPreview()
    {
        IsLatexPreviewVisible = !IsLatexPreviewVisible;
    }

    [RelayCommand]
    private void WrapWithDisplayLatex()
    {
        if (string.IsNullOrWhiteSpace(ContentText)) return;
        ContentText = LatexNormalizer.WrapDisplay(ContentText);
        IsLatexPreviewVisible = true;
        StatusNote = Loc.T(LKeys.Editor_StatusWrappedLatex);
    }

    [RelayCommand]
    private void FormatSqlOrJson()
    {
        if (string.IsNullOrWhiteSpace(ContentText)) return;
        ContentText = SpecialPasteTransformer.FormatJsonOrSql(ContentText);
        StatusNote = Loc.T(LKeys.Editor_StatusFormatted);
    }

    [RelayCommand]
    private void RemoveEmptyLines()
    {
        if (string.IsNullOrWhiteSpace(ContentText)) return;
        ContentText = SpecialPasteTransformer.RemoveEmptyLines(ContentText);
        StatusNote = Loc.T(LKeys.Editor_StatusRemovedBlankLines);
    }

    [RelayCommand]
    private void ToggleBase64()
    {
        if (string.IsNullOrWhiteSpace(ContentText)) return;
        ContentText = SpecialPasteTransformer.ToggleBase64(ContentText);
        StatusNote = Loc.T(LKeys.Editor_StatusBase64);
    }

    [RelayCommand]
    private void ToggleAddGroup() => IsAddingGroup = !IsAddingGroup;

    [RelayCommand]
    private async Task CreateGroupInlineAsync()
    {
        var name = NewGroupName?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        var created = await _historyService.CreateGroupAsync(name, Loc.T(LKeys.Editor_CustomGroupDesc));
        var vm = new ClipGroupViewModel(created);
        AvailableGroups.Add(vm);
        SelectedGroup = vm;
        NewGroupName = string.Empty;
        IsAddingGroup = false;
        StatusNote = Loc.F(LKeys.Editor_StatusGroupCreated, created.Name);
    }

    [RelayCommand]
    private async Task SaveChangesAsync()
    {
        var groupId = SelectedGroup is { Id: > 0 } ? SelectedGroup.Id : (long?)null;
        var hotkey = string.IsNullOrWhiteSpace(QuickKeyGesture) ? null : QuickKeyGesture.Trim();

        try
        {
            ClipboardEntry? saved;
            if (EditingEntryId.HasValue)
            {
                saved = await _historyService.UpdateEntryPropertiesAsync(
                    EditingEntryId.Value,
                    IsTextEditable ? ContentText : null,
                    AliasText,
                    groupId,
                    IsPinned,
                    NeverAutoDelete,
                    hotkey);
            }
            else
            {
                saved = await _historyService.CreateManualTextClipAsync(
                    ContentText,
                    AliasText,
                    groupId,
                    IsPinned,
                    NeverAutoDelete,
                    hotkey);
            }

            Completed?.Invoke(this, saved);
        }
        catch (Exception ex)
        {
            AppLoggerHub.CreateLogger<ClipEditorViewModel>().ViewModelOperationFailed(ex, nameof(ClipEditorViewModel), "SaveClip");
            StatusNote = ex.Message;
        }
    }

    [RelayCommand]
    private async Task SaveAsNewClipAsync()
    {
        if (string.IsNullOrWhiteSpace(ContentText))
        {
            StatusNote = Loc.T(LKeys.Editor_StatusContentEmpty);
            return;
        }

        var groupId = SelectedGroup is { Id: > 0 } ? SelectedGroup.Id : (long?)null;
        var saved = await _historyService.CreateManualTextClipAsync(
            ContentText,
            string.IsNullOrWhiteSpace(AliasText) ? null : AliasText + Loc.T(LKeys.Editor_CopyAliasSuffix),
            groupId,
            IsPinned,
            NeverAutoDelete,
            hotkeyGesture: null);
        Completed?.Invoke(this, saved);
    }

    [RelayCommand]
    private void Cancel() => Cancelled?.Invoke(this, EventArgs.Empty);
}
