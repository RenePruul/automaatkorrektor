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
    public sealed record CorrectionFailed(DetectionFailure Failure) : CheckState;
}

/// <summary>
/// Corrects the selected text on request and exposes the state shown to the user. Only the newest request
/// may publish a result. Call it from one thread.
/// </summary>
public sealed class LanguageCheckController(
    SettingsStore settings,
    ISelectionReader reader,
    ILanguageDetector detector,
    ICorrector corrector
) : INotifyPropertyChanged
{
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
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(State)));
        }
    } = new CheckState.Ready();

    /// <summary>Reads the selected text and asks for corrections, or for consent when it is missing.</summary>
    public Task CheckAsync()
    {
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
