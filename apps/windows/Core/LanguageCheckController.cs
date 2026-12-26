using System.ComponentModel;

namespace Automaatkorrektor.Core;

public abstract record CheckState
{
    public sealed record Ready : CheckState;
    public sealed record Checking : CheckState;
    public sealed record Blocked(SelectionProblem Problem) : CheckState;
    public sealed record ConsentRequired(ServiceOrigin Origin) : CheckState;
    public sealed record CorrectionConsentRequired : CheckState;

    /// <summary>The text does not seem Estonian, so it was not sent to the corrector.</summary>
    public sealed record OtherLanguage : CheckState;
    public sealed record Correcting : CheckState;
    public sealed record Corrected(CorrectionResult Result) : CheckState;
    public sealed record Applying : CheckState;
    public sealed record Applied(int Changes) : CheckState;
    public sealed record CorrectionFailed(DetectionFailure Failure) : CheckState;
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
                await replacer.ReplaceAsync(result.Original, changes, cancellation);
                return new CheckState.Applied(changes.Count);
            }
        );
    }

    private List<int> AcceptedIndexes() => [.. Suggestions.Select(shown => shown.Index)];

    /// <summary>Reads the selected text and asks for corrections, or for consent when it is missing.</summary>
    public Task CheckAsync()
    {
        // A replacement cannot be stopped half way, and a new read would use the same clipboard and keys.
        if (State is CheckState.Applying)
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
        catch (DetectionException error)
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
        State = new CheckState.Ready();
    }

    /// <summary>Stores the consent that was asked for. The caller then starts a new check.</summary>
    public void GrantConsent()
    {
        if (State is CheckState.ConsentRequired { Origin: var origin })
        {
            settings.Save(settings.Current with { ConsentedOrigin = origin });
            State = new CheckState.Ready();
        }
        else if (State is CheckState.CorrectionConsentRequired)
        {
            settings.Save(settings.Current with { AllowCorrections = true });
            State = new CheckState.Ready();
        }
    }

    private async Task<CheckState> RunAsync(CancellationToken cancellation)
    {
        var endpoint = settings.Current.Endpoint;
        if (MissingConsent(endpoint) is { } missing)
        {
            return missing;
        }

        var text = await reader.ReadAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();

        // Consent may have been revoked while the text was being read.
        if (MissingConsent(endpoint) is { } revoked)
        {
            return revoked;
        }

        if (await IsOtherLanguageAsync(text, endpoint, cancellation))
        {
            _otherLanguageText = text;
            return new CheckState.OtherLanguage();
        }

        State = new CheckState.Correcting();
        return await CorrectAsync(text, cancellation);
    }

    private CheckState? MissingConsent(ServiceEndpoint endpoint) =>
        !settings.Current.AllowCorrections ? new CheckState.CorrectionConsentRequired()
        : !settings.Current.MaySendTo(endpoint) ? new CheckState.ConsentRequired(endpoint.ConsentOrigin!)
        : null;

    /// <summary>Language detection only helps, so corrections work without it as well.</summary>
    private async Task<bool> IsOtherLanguageAsync(
        string text,
        ServiceEndpoint endpoint,
        CancellationToken cancellation
    )
    {
        try
        {
            var verdict = await detector.DetectAsync(text, endpoint, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return verdict == LanguageVerdict.NotEstonian;
        }
        catch (DetectionException)
        {
            cancellation.ThrowIfCancellationRequested();
            return false;
        }
    }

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
