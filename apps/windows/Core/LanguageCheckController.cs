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

    /// <param name="AlreadyApplied">How many suggestions are already in the text.</param>
    /// <param name="Problem">Why the shown suggestions cannot be applied yet.</param>
    /// <param name="IsWholeField">Nothing was selected, so all text of the field was checked.</param>
    public sealed record Corrected(
        CorrectionResult Result,
        int AlreadyApplied = 0,
        SelectionProblem? Problem = null,
        bool IsWholeField = false
    ) : CheckState;

    /// <param name="Rest">The suggestions that stay on screen while one is put into the text.</param>
    public sealed record Applying(CorrectionResult? Rest = null) : CheckState;
    public sealed record Applied(int Changes, bool CanUndo) : CheckState;
    public sealed record Undoing : CheckState;
    public sealed record Undone : CheckState;
    public sealed record CorrectionFailed(ServiceFailure Failure) : CheckState;
}

/// <summary>A suggestion that is still shown, with its number in the correction result.</summary>
public sealed record ShownSuggestion(int Index, Suggestion Suggestion);

/// <summary>
/// Corrects the selected text on request and exposes the state shown to the user. Only the newest request
/// may publish a result. Call it from one thread.
/// </summary>
/// <param name="report">Receives every failure, also those that the user can solve.</param>
public sealed class LanguageCheckController(
    SettingsStore settings,
    ISelectionReader reader,
    ILanguageDetector detector,
    ICorrector corrector,
    ITextReplacer replacer,
    Action<Exception>? report = null
) : INotifyPropertyChanged
{
    private readonly HashSet<int> _dismissed = [];
    private CancellationTokenSource? _active;

    /// <summary>Text in another language, kept only while the user may still ask to correct it.</summary>
    private CheckedText? _otherLanguageText;

    private sealed record CheckedText(string Text, bool IsWholeField);

    /// <summary>Takes back the corrections made since the last check.</summary>
    private ITextUndo? _undo;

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
        Shown is { Suggestions: var suggestions }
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

    private CorrectionResult? Shown =>
        State switch
        {
            CheckState.Corrected { Result: var result } => result,
            CheckState.Applying { Rest: var rest } => rest,
            _ => null,
        };

    /// <summary>The checked text with the shown suggestions applied, or null when unknown.</summary>
    public string? CorrectedText =>
        Shown?.CorrectedWith(AcceptedIndexes());

    /// <summary>Whether the shown suggestions can be put into the text.</summary>
    public bool CanApply => State is CheckState.Corrected && Suggestions.Count > 0 && CorrectedText is not null;

    /// <summary>Whether everything was reviewed or applied and the corrections can be taken back.</summary>
    public bool CanUndo =>
        _undo is not null
        && (State is CheckState.Applied || (State is CheckState.Corrected { AlreadyApplied: > 0 } && Suggestions.Count == 0));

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
            State is not CheckState.Corrected { Result: var result } shown
            || result.ChangesFor(AcceptedIndexes()) is not { Count: > 0 } changes
        )
        {
            return Task.CompletedTask;
        }

        return ReplaceAsync(shown, changes, rest: null, canReturn: shown.AlreadyApplied > 0);
    }

    /// <summary>Puts one suggestion into the application and keeps the others for the changed text.</summary>
    public Task ApplySuggestionAsync(int index)
    {
        var accepted = AcceptedIndexes();
        if (
            State is not CheckState.Corrected { Result: var result } shown
            || !accepted.Remove(index)
            || result.ChangesFor([index]) is not { Count: > 0 } changes
        )
        {
            return Task.CompletedTask;
        }

        var rest = accepted.Count > 0 ? result.After(index, accepted) : null;
        return ReplaceAsync(shown, changes, rest, canReturn: true);
    }

    /// <param name="canReturn">Shows the suggestions again when nothing could be changed.</param>
    private Task ReplaceAsync(
        CheckState.Corrected current,
        IReadOnlyList<TextChange> changes,
        CorrectionResult? rest,
        bool canReturn
    )
    {
        var (result, applied, _, isWholeField) = current;
        var shown = result.Only(AcceptedIndexes());
        var previous = _undo;
        return PublishAsync(
            new CheckState.Applying(rest),
            async cancellation =>
            {
                Replacement replacement;
                try
                {
                    replacement = await ChangeTextAsync(
                        () =>
                            replacer.ReplaceAsync(
                                result.Original,
                                changes,
                                keepSelected: rest is not null,
                                isWholeField,
                                cancellation
                            )
                    );
                }
                catch (SelectionException error)
                    when (error.Problem == SelectionProblem.CannotReplace // The user is told to copy the corrected text.
                        || (canReturn && error.Problem != SelectionProblem.PartlyChanged)
                    )
                {
                    report?.Invoke(error);
                    _undo = cancellation.IsCancellationRequested ? null : previous;
                    return new CheckState.Corrected(shown, applied, error.Problem, isWholeField);
                }

                var undo = replacement.Undo;
                if (applied > 0)
                {
                    undo = previous is null ? null : undo?.Including(previous);
                }

                _undo = cancellation.IsCancellationRequested ? null : undo;
                return rest is null
                    ? new CheckState.Applied(applied + changes.Count, undo is not null)
                    : new CheckState.Corrected(
                        rest,
                        applied + changes.Count,
                        replacement.IsSelected ? null : SelectionProblem.NoSelection,
                        isWholeField
                    );
            }
        );
    }

    /// <summary>
    /// What the shortcut does: applies the shown suggestions, or checks the selected text when
    /// there are none or when the user has selected something else or nothing meanwhile.
    /// </summary>
    public async Task CheckOrApplyAsync()
    {
        if (CanApply)
        {
            await ApplyAsync();
            if (
                State
                is not (
                    CheckState.Blocked { Problem: SelectionProblem.TextChanged or SelectionProblem.NoSelection }
                    or CheckState.Corrected { Problem: SelectionProblem.TextChanged }
                )
            )
            {
                return;
            }
        }

        await CheckAsync();
    }

    /// <summary>Takes back the corrections that were just made.</summary>
    public Task UndoAsync()
    {
        if (!CanUndo || _undo is not { } undo)
        {
            return Task.CompletedTask;
        }

        return PublishAsync(
            new CheckState.Undoing(),
            async _ =>
            {
                await ChangeTextAsync(async () =>
                {
                    await undo.RunAsync();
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
        if (State is not CheckState.OtherLanguage || _otherLanguageText is not { } found)
        {
            return Task.CompletedTask;
        }

        _otherLanguageText = null;
        return PublishAsync(new CheckState.Correcting(), cancellation => CorrectAsync(found, cancellation));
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
            report?.Invoke(error);
            result = new CheckState.Blocked(error.Problem);
        }
        catch (ServiceException error)
        {
            report?.Invoke(error);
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
            settings.Save(settings.Current with { AllowCorrections = true, AllowWholeField = true });
            State = new CheckState.Ready();
        }
    }

    private async Task<CheckState> RunAsync(CancellationToken cancellation)
    {
        if (!settings.Current.AllowCorrections)
        {
            return new CheckState.CorrectionConsentRequired();
        }

        var (text, isWholeField) = await ReadAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (isWholeField && !settings.Current.AllowWholeField)
        {
            return new CheckState.CorrectionConsentRequired(); // The earlier consent was only for selected text.
        }

        var words = EmbeddedObjects.Hide(text);
        if (string.IsNullOrWhiteSpace(words))
        {
            return new CheckState.Blocked(SelectionProblem.NoSelection); // For example only an image.
        }

        var isOtherLanguage = await IsOtherLanguageAsync(words, cancellation);
        cancellation.ThrowIfCancellationRequested();
        if (isOtherLanguage)
        {
            _otherLanguageText = new CheckedText(text, isWholeField);
            return new CheckState.OtherLanguage();
        }

        State = new CheckState.Correcting();
        return await CorrectAsync(new CheckedText(text, isWholeField), cancellation);
    }

    /// <summary>Reads the selected text, or all text of the field when nothing is selected.</summary>
    private async Task<CheckedText> ReadAsync(CancellationToken cancellation)
    {
        try
        {
            return new CheckedText(await reader.ReadAsync(cancellation), IsWholeField: false);
        }
        catch (SelectionException error) when (error.Problem == SelectionProblem.NoSelection)
        {
            return new CheckedText(await reader.ReadFieldAsync(cancellation), IsWholeField: true);
        }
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
            report?.Invoke(error);
            return false;
        }
    }

    /// <summary>Consent may have been revoked while the text was being read.</summary>
    private async Task<CheckState> CorrectAsync(CheckedText found, CancellationToken cancellation) =>
        settings.Current.AllowCorrections
            ? new CheckState.Corrected(
                await corrector.CorrectAsync(found.Text, cancellation),
                IsWholeField: found.IsWholeField
            )
            : new CheckState.CorrectionConsentRequired();

    private void CancelActive()
    {
        var active = _active;
        _active = null;
        active?.Cancel();
    }
}
