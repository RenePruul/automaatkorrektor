using System.ComponentModel;

namespace Automaatkorrektor.Core;

public abstract record CheckState
{
    public sealed record Ready : CheckState;
    public sealed record Checking : CheckState;
    public sealed record Verdict(LanguageVerdict Value) : CheckState;
    public sealed record Blocked(SelectionProblem Problem) : CheckState;
    public sealed record ConsentRequired(ServiceOrigin Origin) : CheckState;
    public sealed record Failed(DetectionFailure Failure) : CheckState;
    public sealed record CorrectionConsentRequired(LanguageVerdict Value) : CheckState;
    public sealed record Correcting : CheckState;
    public sealed record Corrected(CorrectionResult Result) : CheckState;
    public sealed record CorrectionFailed(DetectionFailure Failure) : CheckState;
}

/// <summary>
/// Runs explicit checks and exposes the state shown to the user. Only the newest check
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

    /// <summary>The checked text, kept only while its result is shown.</summary>
    private string? _checkedText;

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

    /// <summary>Corrections are offered unless the text is known to be in another language.</summary>
    public bool CanCorrect =>
        _checkedText is not null && State is CheckState.Verdict { Value: not LanguageVerdict.NotEstonian };

    public Task CheckAsync()
    {
        _checkedText = null;
        return PublishAsync(new CheckState.Checking(), RunAsync, failure => new CheckState.Failed(failure));
    }

    /// <summary>Sends the checked text to the correction service, if the user has allowed it.</summary>
    public async Task CorrectAsync()
    {
        if (!CanCorrect || State is not CheckState.Verdict { Value: var verdict })
        {
            return;
        }

        if (!settings.Current.AllowCorrections)
        {
            State = new CheckState.CorrectionConsentRequired(verdict);
            return;
        }

        var text = _checkedText!;
        await PublishAsync(
            new CheckState.Correcting(),
            async cancellation => new CheckState.Corrected(await corrector.CorrectAsync(text, cancellation)),
            failure => new CheckState.CorrectionFailed(failure)
        );
    }

    private async Task PublishAsync(
        CheckState progress,
        Func<CancellationToken, Task<CheckState>> run,
        Func<DetectionFailure, CheckState> failed
    )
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
            result = failed(error.Failure);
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
        _checkedText = null;
        State = new CheckState.Ready();
    }

    /// <summary>Stores consent. Text is sent only when the user asks again.</summary>
    public void GrantConsent()
    {
        if (State is CheckState.ConsentRequired { Origin: var origin })
        {
            settings.Save(settings.Current with { ConsentedOrigin = origin });
            State = new CheckState.Ready();
        }
        else if (State is CheckState.CorrectionConsentRequired { Value: var verdict })
        {
            settings.Save(settings.Current with { AllowCorrections = true });
            State = new CheckState.Verdict(verdict);
        }
    }

    private async Task<CheckState> RunAsync(CancellationToken cancellation)
    {
        var endpoint = settings.Current.Endpoint;
        if (!settings.Current.MaySendTo(endpoint))
        {
            return new CheckState.ConsentRequired(endpoint.ConsentOrigin!);
        }

        var text = await reader.ReadAsync(cancellation);
        cancellation.ThrowIfCancellationRequested();

        // Consent may have been revoked while the text was being read.
        if (!settings.Current.MaySendTo(endpoint))
        {
            return new CheckState.ConsentRequired(endpoint.ConsentOrigin!);
        }

        var verdict = await detector.DetectAsync(text, endpoint, cancellation);
        cancellation.ThrowIfCancellationRequested();
        _checkedText = text;
        return new CheckState.Verdict(verdict);
    }

    private void CancelActive()
    {
        var active = _active;
        _active = null;
        active?.Cancel();
    }
}
