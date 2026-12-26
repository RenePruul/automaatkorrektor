using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public sealed class LanguageCheckControllerTests : IDisposable
{
    private static readonly ServiceEndpoint Remote = ServiceEndpoint.Parse("https://keel.example.ee");
    private readonly TemporarySettings _files = new();
    private readonly SettingsStore _settings;
    private readonly FakeReader _reader = new();
    private readonly FakeDetector _detector = new();
    private readonly FakeCorrector _corrector = new();
    private readonly LanguageCheckController _controller;

    public LanguageCheckControllerTests()
    {
        _settings = _files.Open();
        _controller = new LanguageCheckController(_settings, _reader, _detector, _corrector);
    }

    public void Dispose() => _files.Dispose();

    [Fact]
    public async Task A_check_goes_straight_to_corrections()
    {
        Allow();
        var states = new List<CheckState>();
        _controller.PropertyChanged += (_, _) => states.Add(_controller.State);
        await _controller.CheckAsync();
        Assert.Equal(
            [new CheckState.Checking(), new CheckState.Correcting(), new CheckState.Corrected(FakeCorrector.Result)],
            states
        );
        Assert.Equal(["Tere"], _detector.Texts);
        Assert.Equal(["Tere"], _corrector.Texts);
    }

    [Fact]
    public async Task Missing_consent_is_asked_before_text_is_read()
    {
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.CorrectionConsentRequired(), _controller.State);
        Assert.Equal(0, _reader.Reads);

        _controller.GrantConsent();
        Assert.True(_files.Open().Current.AllowCorrections);
        Assert.Empty(_corrector.Texts);

        await _controller.CheckAsync();
        Assert.Equal(new CheckState.Corrected(FakeCorrector.Result), _controller.State);
    }

    [Fact]
    public async Task Remote_language_service_needs_its_own_consent()
    {
        Allow();
        _settings.Save(_settings.Current with { Endpoint = Remote });
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.ConsentRequired(Remote.ConsentOrigin!), _controller.State);
        Assert.Equal(0, _reader.Reads);

        _controller.GrantConsent();
        Assert.True(_files.Open().Current.MaySendTo(Remote));
        await _controller.CheckAsync();
        Assert.Equal(["Tere"], _detector.Texts);
        Assert.Equal(["Tere"], _corrector.Texts);
    }

    [Fact]
    public async Task Consent_revoked_during_the_read_stops_before_sending()
    {
        Allow();
        _reader.OnRead = () => _settings.Save(_settings.Current with { AllowCorrections = false });
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.CorrectionConsentRequired(), _controller.State);
        Assert.Empty(_detector.Texts);
        Assert.Empty(_corrector.Texts);
    }

    [Fact]
    public async Task Consent_revoked_during_detection_stops_before_correcting()
    {
        Allow();
        _detector.OnDetect = () => _settings.Save(_settings.Current with { AllowCorrections = false });
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.CorrectionConsentRequired(), _controller.State);
        Assert.Empty(_corrector.Texts);
    }

    [Fact]
    public async Task Address_changed_during_the_read_applies_to_the_next_check()
    {
        Allow();
        _reader.OnRead = () => _settings.Save(_settings.Current with { Endpoint = Remote });
        await _controller.CheckAsync();
        Assert.Equal([ServiceEndpoint.Default], _detector.Endpoints);
    }

    [Fact]
    public async Task Uncertain_language_is_corrected()
    {
        Allow();
        _detector.Verdict = LanguageVerdict.Uncertain;
        await _controller.CheckAsync();
        Assert.Equal(["Tere"], _corrector.Texts);
    }

    [Fact]
    public async Task Another_language_is_corrected_only_when_the_user_insists()
    {
        Allow();
        _detector.Verdict = LanguageVerdict.NotEstonian;
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.OtherLanguage(), _controller.State);
        Assert.Empty(_corrector.Texts);

        await _controller.CorrectAnywayAsync();
        Assert.Equal(["Tere"], _corrector.Texts);
        Assert.Equal(new CheckState.Corrected(FakeCorrector.Result), _controller.State);

        await _controller.CorrectAnywayAsync();
        Assert.Single(_corrector.Texts);
    }

    [Fact]
    public async Task Corrections_work_without_the_language_service()
    {
        Allow();
        _detector.Failure = DetectionFailure.Unavailable;
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.Corrected(FakeCorrector.Result), _controller.State);
    }

    [Fact]
    public async Task Dismissing_discards_a_late_read_without_sending()
    {
        Allow();
        _reader.Pending = new TaskCompletionSource<string>();
        var check = _controller.CheckAsync();
        _controller.Dismiss();
        _reader.Pending.SetResult("hiline");
        await check;
        Assert.Equal(new CheckState.Ready(), _controller.State);
        Assert.Empty(_detector.Texts);
        Assert.Empty(_corrector.Texts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(DetectionFailure.Timeout)]
    public async Task Dismissing_during_detection_sends_nothing_to_the_corrector(DetectionFailure? failure)
    {
        Allow();
        _detector.OnDetect = () => _controller.Dismiss();
        _detector.Failure = failure;
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.Ready(), _controller.State);
        Assert.Empty(_corrector.Texts);
    }

    [Fact]
    public async Task Dismissing_discards_late_corrections()
    {
        Allow();
        _corrector.Pending = new TaskCompletionSource<CorrectionResult>();
        var check = _controller.CheckAsync();
        Assert.Equal(new CheckState.Correcting(), _controller.State);
        _controller.Dismiss();
        _corrector.Pending.SetResult(FakeCorrector.Result);
        await check;
        Assert.Equal(new CheckState.Ready(), _controller.State);
    }

    [Fact]
    public async Task Only_the_newest_check_publishes()
    {
        Allow();
        var first = _reader.Pending = new TaskCompletionSource<string>();
        var firstCheck = _controller.CheckAsync();
        _reader.Pending = null;
        await _controller.CheckAsync();
        first.SetException(new SelectionException(SelectionProblem.NoSelection));
        await firstCheck;
        Assert.Equal(new CheckState.Corrected(FakeCorrector.Result), _controller.State);
    }

    [Fact]
    public async Task Problems_become_states()
    {
        Allow();
        _reader.OnRead = () => throw new SelectionException(SelectionProblem.TooLong);
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.Blocked(SelectionProblem.TooLong), _controller.State);

        _reader.OnRead = null;
        _corrector.Failure = DetectionFailure.Timeout;
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.CorrectionFailed(DetectionFailure.Timeout), _controller.State);
    }

    [Fact]
    public void Every_state_has_text()
    {
        CheckState[] states =
        [
            new CheckState.ConsentRequired(Remote.ConsentOrigin!),
            new CheckState.Ready(),
            new CheckState.Checking(),
            new CheckState.OtherLanguage(),
            new CheckState.CorrectionConsentRequired(),
            new CheckState.Correcting(),
            new CheckState.Corrected(FakeCorrector.Result),
            new CheckState.Corrected(new CorrectionResult([], "Tere")),
            .. Enum.GetValues<SelectionProblem>().Select(p => new CheckState.Blocked(p)),
            .. Enum.GetValues<DetectionFailure>().Select(f => new CheckState.CorrectionFailed(f)),
        ];
        Assert.All(states, state => Assert.NotEmpty(Presentation.For(state).Title));
        Assert.Contains("https://keel.example.ee", Presentation.For(states[0]).Detail);
    }

    private void Allow() => _settings.Save(_settings.Current with { AllowCorrections = true });

    private sealed class FakeReader : ISelectionReader
    {
        public int Reads { get; private set; }
        public Action? OnRead { get; set; }
        public TaskCompletionSource<string>? Pending { get; set; }

        public Task<string> ReadAsync(CancellationToken cancellation)
        {
            Reads++;
            OnRead?.Invoke();
            return Pending?.Task ?? Task.FromResult("Tere");
        }
    }

    private sealed class FakeDetector : ILanguageDetector
    {
        public List<string> Texts { get; } = [];
        public List<ServiceEndpoint> Endpoints { get; } = [];
        public Action? OnDetect { get; set; }
        public DetectionFailure? Failure { get; set; }
        public LanguageVerdict Verdict { get; set; } = LanguageVerdict.Estonian;

        public Task<LanguageVerdict> DetectAsync(string text, ServiceEndpoint endpoint, CancellationToken cancellation)
        {
            Texts.Add(text);
            Endpoints.Add(endpoint);
            OnDetect?.Invoke();
            return Failure is { } failure
                ? throw new DetectionException(failure)
                : Task.FromResult(Verdict);
        }
    }

    private sealed class FakeCorrector : ICorrector
    {
        public static readonly CorrectionResult Result = new([new Suggestion("a", "b", "c")], "b");
        public List<string> Texts { get; } = [];
        public DetectionFailure? Failure { get; set; }
        public TaskCompletionSource<CorrectionResult>? Pending { get; set; }

        public Task<CorrectionResult> CorrectAsync(string text, CancellationToken cancellation)
        {
            Texts.Add(text);
            return Failure is { } failure
                ? throw new DetectionException(failure)
                : Pending?.Task ?? Task.FromResult(Result);
        }
    }
}
