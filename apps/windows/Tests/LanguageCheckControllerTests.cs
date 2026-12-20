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
    public async Task Local_check_publishes_checking_and_then_the_verdict()
    {
        var states = new List<CheckState>();
        _controller.PropertyChanged += (_, _) => states.Add(_controller.State);
        await _controller.CheckAsync();
        Assert.Equal([new CheckState.Checking(), new CheckState.Verdict(LanguageVerdict.Estonian)], states);
        Assert.Equal(["Tere"], _detector.Texts);
    }

    [Fact]
    public async Task Remote_service_without_consent_blocks_before_text_is_read()
    {
        _settings.Save(_settings.Current with { Endpoint = Remote });
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.ConsentRequired(Remote.ConsentOrigin!), _controller.State);
        Assert.Equal(0, _reader.Reads);

        _controller.GrantConsent();
        Assert.Equal(new CheckState.Ready(), _controller.State);
        Assert.Empty(_detector.Texts); // Granting consent must not send anything by itself.

        await _controller.CheckAsync();
        Assert.Equal(["Tere"], _detector.Texts);
        Assert.True(_files.Open().Current.MaySendTo(Remote));
    }

    [Fact]
    public async Task Consent_revoked_during_the_read_stops_before_sending()
    {
        _settings.Save(_settings.Current with { Endpoint = Remote, ConsentedOrigin = Remote.ConsentOrigin });
        _reader.OnRead = () => _settings.Save(_settings.Current with { ConsentedOrigin = null });
        await _controller.CheckAsync();
        Assert.IsType<CheckState.ConsentRequired>(_controller.State);
        Assert.Empty(_detector.Texts);
    }

    [Fact]
    public async Task Address_changed_during_the_read_applies_to_the_next_check()
    {
        _reader.OnRead = () => _settings.Save(_settings.Current with { Endpoint = Remote });
        await _controller.CheckAsync();
        Assert.Equal([ServiceEndpoint.Default], _detector.Endpoints);
    }

    [Fact]
    public async Task Dismissing_discards_a_late_read_without_sending()
    {
        _reader.Pending = new TaskCompletionSource<string>();
        var check = _controller.CheckAsync();
        _controller.Dismiss();
        _reader.Pending.SetResult("hiline");
        await check;
        Assert.Equal(new CheckState.Ready(), _controller.State);
        Assert.Empty(_detector.Texts);
    }

    [Fact]
    public async Task Only_the_newest_check_publishes()
    {
        var first = _reader.Pending = new TaskCompletionSource<string>();
        var firstCheck = _controller.CheckAsync();
        _reader.Pending = null;
        await _controller.CheckAsync();
        first.SetException(new SelectionException(SelectionProblem.NoSelection));
        await firstCheck;
        Assert.Equal(new CheckState.Verdict(LanguageVerdict.Estonian), _controller.State);
    }

    [Fact]
    public async Task Problems_become_states()
    {
        _reader.OnRead = () => throw new SelectionException(SelectionProblem.TooLong);
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.Blocked(SelectionProblem.TooLong), _controller.State);

        _reader.OnRead = null;
        _detector.Failure = DetectionFailure.Unavailable;
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.Failed(DetectionFailure.Unavailable), _controller.State);
    }

    [Fact]
    public async Task Corrections_need_consent_and_a_second_request()
    {
        await _controller.CheckAsync();
        Assert.True(_controller.CanCorrect);
        Assert.Empty(_corrector.Texts); // Checking the language must not send text to the corrector.

        await _controller.CorrectAsync();
        Assert.IsType<CheckState.CorrectionConsentRequired>(_controller.State);
        _controller.GrantConsent();
        Assert.Equal(new CheckState.Verdict(LanguageVerdict.Estonian), _controller.State);
        Assert.Empty(_corrector.Texts);
        Assert.True(_files.Open().Current.AllowCorrections);

        await _controller.CorrectAsync();
        Assert.Equal(["Tere"], _corrector.Texts);
        Assert.Equal(new CheckState.Corrected(FakeCorrector.Result), _controller.State);
    }

    [Theory]
    [InlineData(LanguageVerdict.Estonian, true)]
    [InlineData(LanguageVerdict.Uncertain, true)]
    [InlineData(LanguageVerdict.NotEstonian, false)]
    public async Task Corrections_are_not_offered_for_other_languages(LanguageVerdict verdict, bool offered)
    {
        _settings.Save(_settings.Current with { AllowCorrections = true });
        _detector.Verdict = verdict;
        await _controller.CheckAsync();
        Assert.Equal(offered, _controller.CanCorrect);
        await _controller.CorrectAsync();
        Assert.Equal(offered ? 1 : 0, _corrector.Texts.Count);
    }

    [Fact]
    public async Task Dismissing_forgets_the_text_and_discards_late_corrections()
    {
        _settings.Save(_settings.Current with { AllowCorrections = true });
        await _controller.CheckAsync();
        _corrector.Pending = new TaskCompletionSource<CorrectionResult>();
        var correction = _controller.CorrectAsync();
        Assert.Equal(new CheckState.Correcting(), _controller.State);
        _controller.Dismiss();
        _corrector.Pending.SetResult(FakeCorrector.Result);
        await correction;
        Assert.Equal(new CheckState.Ready(), _controller.State);

        await _controller.CorrectAsync();
        Assert.Single(_corrector.Texts);
    }

    [Fact]
    public async Task Correction_failure_has_its_own_state()
    {
        _settings.Save(_settings.Current with { AllowCorrections = true });
        await _controller.CheckAsync();
        _corrector.Failure = DetectionFailure.Timeout;
        await _controller.CorrectAsync();
        Assert.Equal(new CheckState.CorrectionFailed(DetectionFailure.Timeout), _controller.State);
    }

    [Fact]
    public void Every_state_has_text()
    {
        CheckState[] states =
        [
            new CheckState.Ready(),
            new CheckState.Checking(),
            new CheckState.ConsentRequired(Remote.ConsentOrigin!),
            .. Enum.GetValues<LanguageVerdict>().Select(v => new CheckState.Verdict(v)),
            .. Enum.GetValues<SelectionProblem>().Select(p => new CheckState.Blocked(p)),
            .. Enum.GetValues<DetectionFailure>().Select(f => new CheckState.Failed(f)),
            .. Enum.GetValues<DetectionFailure>().Select(f => new CheckState.CorrectionFailed(f)),
            new CheckState.CorrectionConsentRequired(LanguageVerdict.Estonian),
            new CheckState.Correcting(),
            new CheckState.Corrected(FakeCorrector.Result),
            new CheckState.Corrected(new CorrectionResult([], "Tere")),
        ];
        Assert.All(states, state => Assert.NotEmpty(Presentation.For(state).Title));
        Assert.Contains("https://keel.example.ee", Presentation.For(states[2]).Detail);
    }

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
        public DetectionFailure? Failure { get; set; }
        public LanguageVerdict Verdict { get; set; } = LanguageVerdict.Estonian;

        public Task<LanguageVerdict> DetectAsync(string text, ServiceEndpoint endpoint, CancellationToken cancellation)
        {
            Texts.Add(text);
            Endpoints.Add(endpoint);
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
