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
}

/// <summary>
/// Runs explicit checks and exposes the state shown to the user. Only the newest check
/// may publish a result. Call it from one thread.
/// </summary>
public sealed class LanguageCheckController(
    SettingsStore settings,
    ISelectionReader reader,
    ILanguageDetector detector
) : INotifyPropertyChanged
{
    private CancellationTokenSource? _active;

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

    public async Task CheckAsync()
    {
        CancelActive();
        using var cancellation = new CancellationTokenSource();
        _active = cancellation;
        State = new CheckState.Checking();

        CheckState result;
        try
        {
            result = await RunAsync(cancellation.Token);
        }
        catch (SelectionException error)
        {
            result = new CheckState.Blocked(error.Problem);
        }
        catch (DetectionException error)
        {
            result = new CheckState.Failed(error.Failure);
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

    /// <summary>Stops the running check and forgets its result.</summary>
    public void Dismiss()
    {
        CancelActive();
        State = new CheckState.Ready();
    }

    /// <summary>Stores consent. Text is sent only when the user starts another check.</summary>
    public void GrantConsent()
    {
        if (State is CheckState.ConsentRequired { Origin: var origin })
        {
            settings.Save(settings.Current with { ConsentedOrigin = origin });
            State = new CheckState.Ready();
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

        return new CheckState.Verdict(await detector.DetectAsync(text, endpoint, cancellation));
    }

    private void CancelActive()
    {
        var active = _active;
        _active = null;
        active?.Cancel();
    }
}
