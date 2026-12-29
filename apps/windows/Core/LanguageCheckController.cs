using System.ComponentModel;

namespace Automaatkorrektor.Core;

public abstract record CheckState
{
    public sealed record Ready : CheckState;
    public sealed record Checking : CheckState;
    public sealed record Blocked(SelectionProblem Problem) : CheckState;
    public sealed record CorrectionConsentRequired : CheckState;

    /// <summary>The text does not seem Estonian, so it was not sent to the corrector.</summary>
    public sealed record OtherLanguage : CheckState;
    public sealed record Correcting : CheckState;
    public sealed record Corrected(CorrectionResult Result) : CheckState;
    public sealed record Applying : CheckState;
    public sealed record Applied(int Changes, bool CanUndo) : CheckState;
    public sealed record Undoing : CheckState;
    public sealed record Undone : CheckState;
    public sealed record CorrectionFailed(ServiceFailure Failure) : CheckState;
}

/// <summary>
/// Corrects the selected text on request and exposes the state shown to the user. Only the newest request
/// may publish a result. Call it from one thread.
/// </summary>
/// <summary>A suggestion that is still shown, with its number in the correction result.</summary>
public sealed record ShownSuggestion(int Index, Suggestion Suggestion);

public sealed class LanguageCheckController(
    SettingsStore settings,
    ISelectionReader reader,
    ILanguageDetector detector,
    ICorrector corrector,
    ITextReplacer replacer
) : INotifyPropertyChanged
{
    private readonly HashSet<int> _dismissed = [];
    private CancellationTokenSource? _active;

    /// <summary>Text in another language, kept only while the user may still ask to correct it.</summary>
    private string? _otherLanguageText;

    /// <summary>Takes back the corrections just made; kept only while the state is Applied.</summary>
    private Func<Task>? _undo;

    /// <summary>
    /// A replacement or undo is still sending keys, even when its result has been closed. It cannot
    /// be stopped half way, and a new read would use the same clipboard and keys.
    /// </summary>
    private bool _isChangingText;

    public event PropertyChangedEventHandler? PropertyChanged;

    public CheckState State
    {
        get;
        private set
        {
            field = value;
            _dismissed.Clear();
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));
        }
    } = new CheckState.Ready();

    /// <summary>The suggestions not dismissed and not about a word of the personal dictionary.</summary>
    public IReadOnlyList<ShownSuggestion> Suggestions =>
        State is CheckState.Corrected { Result.Suggestions: var suggestions }
            ? [
                .. suggestions
                    .Select((suggestion, index) => new ShownSuggestion(index, suggestion))
                    .Where(shown =>
                        !_dismissed.Contains(shown.Index)
                        && !(
                            shown.Suggestion.Kind == SuggestionKind.Spelling
                            && shown.Suggestion.Word.Length > 0
                            && settings.Current.Dictionary.Contains(shown.Suggestion.Word)
                        )
                    ),
            ]
            : [];

    /// <summary>The checked text with the shown suggestions applied, or null when unknown.</summary>
    public string? CorrectedText =>
        State is CheckState.Corrected { Result: var result } ? result.CorrectedWith(AcceptedIndexes()) : null;

    /// <summary>Whether the shown suggestions can be put into the text.</summary>
    public bool CanApply => Suggestions.Count > 0 && CorrectedText is not null;

    public void DismissSuggestion(int index)
    {
        if (_dismissed.Add(index))
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Suggestions)));
        }
    }

    /// <exception cref="IOException">The dictionary could not be saved.</exception>
    /// <exception cref="UnauthorizedAccessException">As above.</exception>
    public void AddToDictionary(int index)
    {
        if (Suggestions.FirstOrDefault(shown => shown.Index == index) is not { Suggestion.IsSingleWord: true } shown)
        {
            return;
        }

        settings.Save(settings.Current with { PersonalWords = settings.Current.Dictionary.With(shown.Suggestion.Word) });
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Suggestions)));
    }

    /// <summary>Puts the shown suggestions into the application, if the text has not changed.</summary>
    public Task ApplyAsync()
    {
        if (
            State is not CheckState.Corrected { Result: var result }
            || result.ChangesFor(AcceptedIndexes()) is not { Count: > 0 } changes
        )
        {
            return Task.CompletedTask;
        }

        return PublishAsync(
            new CheckState.Applying(),
            async cancellation =>
            {
                var undo = await ChangeTextAsync(
                    () => replacer.ReplaceAsync(result.Original, changes, cancellation)
                );
                _undo = cancellation.IsCancellationRequested ? null : undo;
                return new CheckState.Applied(changes.Count, undo is not null);
            }
        );
    }

    /// <summary>
    /// What the shortcut does: applies the shown suggestions, or checks the selected text when
    /// there are none or when the user has selected something else meanwhile.
    /// </summary>
    public async Task CheckOrApplyAsync()
    {
        if (CanApply)
        {
            await ApplyAsync();
            if (State is not CheckState.Blocked { Problem: SelectionProblem.TextChanged })
            {
                return;
            }
        }

        await CheckAsync();
    }

    /// <summary>Takes back the corrections that were just made.</summary>
    public Task UndoAsync()
    {
        if (State is not CheckState.Applied || _undo is not { } undo)
        {
            return Task.CompletedTask;
        }

        return PublishAsync(
            new CheckState.Undoing(),
            async _ =>
            {
                await ChangeTextAsync(async () =>
                {
                    await undo();
                    return true;
                });
                return new CheckState.Undone();
            }
        );
    }

    private async Task<T> ChangeTextAsync<T>(Func<Task<T>> change)
    {
        _isChangingText = true;
        try
        {
            return await change();
        }
        finally
        {
            _isChangingText = false;
        }
    }

    private List<int> AcceptedIndexes() => [.. Suggestions.Select(shown => shown.Index)];

    /// <summary>Reads the selected text and asks for corrections, or for consent when it is missing.</summary>
    public Task CheckAsync()
    {
        if (_isChangingText)
        {
            return Task.CompletedTask;
        }

        _otherLanguageText = null;
        return PublishAsync(new CheckState.Checking(), RunAsync);
    }

    /// <summary>Corrects text that does not seem Estonian.</summary>
    public Task CorrectAnywayAsync()
    {
        if (State is not CheckState.OtherLanguage || _otherLanguageText is not { } text)
        {
            return Task.CompletedTask;
        }

        _otherLanguageText = null;
        return PublishAsync(new CheckState.Correcting(), cancellation => CorrectAsync(text, cancellation));
    }

    private async Task PublishAsync(CheckState progress, Func<CancellationToken, Task<CheckState>> run)
    {
        CancelActive();
        _undo = null;
        using var cancellation = new CancellationTokenSource();
        _active = cancellation;
        State = progress;

        CheckState result;
        try
        {
            result = await run(cancellation.Token);
        }
        catch (SelectionException error)
        {
            result = new CheckState.Blocked(error.Problem);
        }
        catch (ServiceException error)
        {
            result = new CheckState.CorrectionFailed(error.Failure);
        }
        catch (OperationCanceledException)
        {
            result = new CheckState.Ready();
        }

        if (_active == cancellation)
        {
            _active = null;
            State = result;
        }
    }

    /// <summary>Stops the running check and forgets its text and result.</summary>
    public void Dismiss()
    {
        CancelActive();
        _otherLanguageText = null;
        _undo = null;
        State = new CheckState.Ready();
    }

    /// <summary>Stores the consent that was asked for. The caller then starts a new check.</summary>
    public void GrantConsent()
    {
        if (State is CheckState.CorrectionConsentRequired)
        {
            settings.Save(settings.Current with { AllowCorrections = true });
            State = new CheckState.Ready();
        }
    }

    private async Task<CheckState> RunAsync(CancellationToken cancellation)
    {
        if (!settings.Current.AllowCorrections)
        {
            return new CheckState.CorrectionConsentRequired();
        }

        var text = await reader.ReadAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();

        var words = EmbeddedObjects.Hide(text);
        if (string.IsNullOrWhiteSpace(words))
        {
            return new CheckState.Blocked(SelectionProblem.NoSelection); // For example only an image.
        }

        var isOtherLanguage = await IsOtherLanguageAsync(words, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (isOtherLanguage)
        {
            _otherLanguageText = text;
            return new CheckState.OtherLanguage();
        }

        State = new CheckState.Correcting();
        return await CorrectAsync(text, cancellation);
    }

    /// <summary>Language detection only helps, so corrections work without it as well.</summary>
    private async Task<bool> IsOtherLanguageAsync(string text, CancellationToken cancellation)
    {
        try
        {
            return await detector.DetectAsync(text, cancellation) == LanguageVerdict.NotEstonian;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Consent may have been revoked while the text was being read.</summary>
    private async Task<CheckState> CorrectAsync(string text, CancellationToken cancellation) =>
        settings.Current.AllowCorrections
            ? new CheckState.Corrected(await corrector.CorrectAsync(text, cancellation))
            : new CheckState.CorrectionConsentRequired();

    private void CancelActive()
    {
        var active = _active;
        _active = null;
        active?.Cancel();
    }
}
