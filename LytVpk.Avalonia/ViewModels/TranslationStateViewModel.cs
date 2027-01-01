using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LytVpk.Avalonia.Services;

namespace LytVpk.Avalonia.ViewModels;

internal sealed partial class TranslationStateViewModel(
    WorkspaceViewModel workspace,
    string taskKey,
    string progressMessage,
    Func<(string CacheKey, string? Title, string? Description)?> getSource,
    Func<bool>? isSourceReady = null,
    CancellationToken lifetimeToken = default) : ObservableObject {

    private string? _cachedKey;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ButtonLabel), nameof(CanTranslate))]
    public partial bool IsTranslating { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ButtonLabel), nameof(ShowTranslatedTitle), nameof(ActiveDescriptionTranslations))]
    public partial bool IsShowingTranslation { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowTranslatedTitle))]
    public partial string? TranslatedTitle { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ActiveDescriptionTranslations))]
    public partial IReadOnlyDictionary<string, string>? DescriptionTranslations { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(Error);
    public bool ShowTranslatedTitle => IsShowingTranslation && !string.IsNullOrWhiteSpace(TranslatedTitle);
    public IReadOnlyDictionary<string, string>? ActiveDescriptionTranslations =>
        IsShowingTranslation ? DescriptionTranslations : null;
    public bool CanTranslate => !IsTranslating && (isSourceReady?.Invoke() ?? getSource() is not null);
    public string ButtonLabel => IsTranslating ? "翻译中…" : IsShowingTranslation ? "显示原文" : "翻译";

    internal void NotifyCanTranslateChanged() => OnPropertyChanged(nameof(CanTranslate));

    [RelayCommand]
    private async Task ToggleAsync() {
        if (!CanTranslate || getSource() is not { } source)
            return;

        if (IsShowingTranslation) {
            IsShowingTranslation = false;
            Error = null;
            return;
        }

        if (_cachedKey == source.CacheKey && (DescriptionTranslations is { Count: > 0 } || TranslatedTitle is not null)) {
            IsShowingTranslation = true;
            Error = null;
            return;
        }

        Error = null;
        IsTranslating = true;
        try {
            ModTranslationResult? result = null;
            var config = TranslationConfig.FromSettings(workspace.State.Settings);
            var status = await workspace.RunTaskAsync(
                new TaskOptions(TaskKind.Network, progressMessage, Key: taskKey,
                    Conflict: TaskConflictPolicy.ReplacePrevious, BlocksExit: false, ErrorNotificationTitle: "翻译失败"),
                async token => {
                    using var linked = lifetimeToken.CanBeCanceled
                        ? CancellationTokenSource.CreateLinkedTokenSource(token, lifetimeToken)
                        : null;
                    result = await TranslationService.Shared.TranslateModAsync(
                        source.Title, source.Description, config, linked?.Token ?? token);
                });

            if (lifetimeToken.IsCancellationRequested || getSource()?.CacheKey != source.CacheKey)
                return;

            if (status == TaskRunStatus.Completed && result is not null) {
                TranslatedTitle = result.Title;
                DescriptionTranslations = result.ToLookup();
                _cachedKey = source.CacheKey;
                IsShowingTranslation = true;
            } else if (status == TaskRunStatus.Failed) {
                Error = "翻译失败，请稍后重试。";
            }
        } catch (Exception exception) when (TaskCoordinator.IsHandledException(exception)) {
            if (!lifetimeToken.IsCancellationRequested && getSource()?.CacheKey == source.CacheKey)
                Error = exception.Message;
        } finally {
            IsTranslating = false;
        }
    }

    internal void Clear() {
        workspace.Tasks.CancelByKey(taskKey, supersede: true);
        _cachedKey = null;
        IsShowingTranslation = false;
        TranslatedTitle = null;
        DescriptionTranslations = null;
        Error = null;
    }
}
