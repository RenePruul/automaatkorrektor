using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public sealed class LanguageCheckControllerTests : IDisposable
{
    private readonly TemporarySettings _files = new();
    private readonly SettingsStore _settings;
    private readonly FakeReader _reader = new();
    private readonly FakeDetector _detector = new();
    private readonly FakeCorrector _corrector = new();
    private readonly FakeReplacer _replacer = new();
    private readonly List<Exception> _reported = [];
    private readonly LanguageCheckController _controller;

    public LanguageCheckControllerTests()
    {
        _settings = _files.Open();
        _controller = new LanguageCheckController(_settings, _reader, _detector, _corrector, _replacer, _reported.Add);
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
    public async Task A_failure_is_reported_with_its_kind()
    {
        Allow();
        await _controller.CheckAsync();
        Assert.Empty(_reported);
        _corrector.Failure = ServiceFailure.ServerError;
        await _controller.CheckAsync();
        Assert.Equal(ServiceFailure.ServerError, Assert.IsType<ServiceException>(Assert.Single(_reported)).Failure);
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
    public async Task The_whole_field_is_corrected_when_nothing_is_selected()
    {
        Allow();
        _reader.HasSelection = false;
        _corrector.Next = Separate;
        await _controller.CheckAsync();
        Assert.Equal(["kogu Tere"], _corrector.Texts);
        await _controller.ApplySuggestionAsync(0);
        Assert.True(_replacer.IsWholeField);
        await _controller.ApplySuggestionAsync(0);
        Assert.True(_replacer.IsWholeField);

        _replacer.Problem = SelectionProblem.TextChanged;
        await _controller.ApplySuggestionAsync(0);
        Assert.Contains("on muutunud", Presentation.For(_controller.State, 1).Detail);
    }

    [Fact]
    public async Task A_selection_is_not_replaced_as_a_whole_field()
    {
        Allow();
        _corrector.Next = Separate;
        await _controller.CheckAsync();
        await _controller.ApplyAsync();
        Assert.False(_replacer.IsWholeField);
    }

    [Fact]
    public async Task Consent_for_selected_text_does_not_cover_the_whole_field()
    {
        _settings.Save(_settings.Current with { AllowCorrections = true });
        _reader.HasSelection = false;
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.CorrectionConsentRequired(), _controller.State);
        Assert.Empty(_corrector.Texts);

        _controller.GrantConsent();
        Assert.True(_files.Open().Current.AllowWholeField);
        await _controller.CheckAsync();
        Assert.Equal(["kogu Tere"], _corrector.Texts);
    }

    [Fact]
    public async Task Correcting_another_language_anyway_remembers_the_whole_field()
    {
        Allow();
        _reader.HasSelection = false;
        _detector.Verdict = LanguageVerdict.NotEstonian;
        await _controller.CheckAsync();
        await _controller.CorrectAnywayAsync();
        Assert.True(Assert.IsType<CheckState.Corrected>(_controller.State).IsWholeField);
    }

    [Fact]
    public async Task Consent_revoked_during_the_read_stops_before_sending()
    {
        Allow();
        _reader.OnRead = () => _settings.Save(_settings.Current with { AllowCorrections = false });
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.CorrectionConsentRequired(), _controller.State);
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
    public async Task Corrections_work_when_language_detection_fails()
    {
        Allow();
        _detector.OnDetect = () => throw new InvalidDataException();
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

    [Fact]
    public async Task Dismissing_during_detection_sends_nothing_to_the_corrector()
    {
        Allow();
        _detector.OnDetect = () => _controller.Dismiss();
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
        _corrector.Failure = ServiceFailure.Timeout;
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.CorrectionFailed(ServiceFailure.Timeout), _controller.State);
    }

    [Fact]
    public void Every_state_has_text()
    {
        CheckState[] states =
        [
            new CheckState.Ready(),
            new CheckState.Checking(),
            new CheckState.OtherLanguage(),
            new CheckState.CorrectionConsentRequired(),
            new CheckState.Correcting(),
            new CheckState.Corrected(FakeCorrector.Result),
            new CheckState.Corrected(new CorrectionResult([], "Tere")),
            new CheckState.Applying(),
            new CheckState.Applied(2, CanUndo: false),
            .. Enum.GetValues<SelectionProblem>().Select(p => new CheckState.Blocked(p)),
            .. Enum.GetValues<ServiceFailure>().Select(f => new CheckState.CorrectionFailed(f)),
        ];
        Assert.All(states, state => Assert.NotEmpty(Presentation.For(state).Title));
    }

    private static readonly CorrectionResult Three = new(
        [
            new Suggestion("arvann", "arvan", "a", SuggestionKind.Spelling, "arvann"),
            new Suggestion("et", "et,", "b", SuggestionKind.Punctuation),
            new Suggestion("Tamm", "Tamme", "c", SuggestionKind.Spelling, "Tamm"),
        ],
        "arvan et, Tamme"
    )
    {
        Original = "arvann et Tamm",
    };

    [Fact]
    public async Task Dismissed_suggestions_are_hidden_and_not_applied()
    {
        Allow();
        _corrector.Next = Three;
        await _controller.CheckAsync();
        Assert.Equal([0, 1, 2], _controller.Suggestions.Select(shown => shown.Index));
        Assert.Equal("arvan et, Tamme", _controller.CorrectedText);

        _controller.DismissSuggestion(1);
        Assert.Equal([0, 2], _controller.Suggestions.Select(shown => shown.Index));
        Assert.Null(_controller.CorrectedText); // A fake result cannot apply only some suggestions.
        Assert.Equal("2 parandussoovitust", Presentation.For(_controller.State, _controller.Suggestions.Count).Title);

        _controller.DismissSuggestion(0);
        _controller.DismissSuggestion(2);
        Assert.Empty(_controller.Suggestions);
        Assert.False(_controller.CanApply);
        Assert.Equal("Kõik soovitused on läbi vaadatud", Presentation.For(_controller.State, 0).Title);

        await _controller.CheckAsync();
        Assert.Equal(3, _controller.Suggestions.Count); // A new check starts again.
    }

    [Fact]
    public async Task Words_of_the_personal_dictionary_are_not_shown_as_mistakes()
    {
        Allow();
        _corrector.Next = Three;
        await _controller.CheckAsync();
        _controller.AddToDictionary(1); // Not a single misspelt word.
        Assert.Equal(PersonalDictionary.Empty, _settings.Current.Dictionary);

        _controller.AddToDictionary(2);
        Assert.Equal(["Tamm"], _files.Open().Current.Dictionary.Words);
        Assert.Equal([0, 1], _controller.Suggestions.Select(shown => shown.Index));

        await _controller.CheckAsync();
        Assert.Equal([0, 1], _controller.Suggestions.Select(shown => shown.Index));
    }

    [Fact]
    public async Task Applying_puts_the_changes_into_the_checked_text()
    {
        Allow();
        _corrector.Next = Three;
        await _controller.CheckAsync();
        var states = new List<CheckState>();
        _controller.PropertyChanged += (_, _) => states.Add(_controller.State);
        await _controller.ApplyAsync();
        Assert.Equal([new CheckState.Applying(), new CheckState.Applied(1, CanUndo: true)], states);
        Assert.Equal("arvann et Tamm", _replacer.Expected);
        Assert.Equal([new TextChange(0, 14, "arvan et, Tamme")], _replacer.Changes);
    }

    [Theory]
    [InlineData(SelectionProblem.TextChanged)]
    [InlineData(SelectionProblem.PartlyChanged)]
    public async Task Failed_replacements_are_reported(SelectionProblem problem)
    {
        Allow();
        _corrector.Next = Three;
        await _controller.CheckAsync();
        _replacer.Problem = problem;
        await _controller.ApplyAsync();
        Assert.Equal(new CheckState.Blocked(problem), _controller.State);
    }

    [Fact]
    public async Task Suggestions_stay_when_the_text_must_be_copied_instead()
    {
        Allow();
        _corrector.Next = Three;
        await _controller.CheckAsync();
        _replacer.Problem = SelectionProblem.CannotReplace;
        await _controller.ApplyAsync();
        Assert.NotNull(_controller.CorrectedText);
        Assert.Contains("Kopeeri", Presentation.For(_controller.State, 1).Detail);
    }

    [Fact]
    public async Task A_new_check_waits_until_the_replacement_is_done()
    {
        Allow();
        _corrector.Next = Three;
        await _controller.CheckAsync();
        _replacer.Pending = new TaskCompletionSource();
        var applying = _controller.ApplyAsync();
        var reads = _reader.Reads;

        await _controller.CheckAsync();
        Assert.Equal(reads, _reader.Reads);
        Assert.Equal(new CheckState.Applying(), _controller.State);

        _replacer.Pending.SetResult();
        await applying;
        Assert.Equal(new CheckState.Applied(1, CanUndo: true), _controller.State);
    }

    [Fact]
    public async Task Nothing_is_applied_without_suggestions()
    {
        Allow();
        _corrector.Next = new CorrectionResult([], "Tere") { Original = "Tere" };
        await _controller.CheckAsync();
        await _controller.ApplyAsync();
        Assert.Null(_replacer.Expected);
    }

    [Fact]
    public async Task Corrections_can_be_taken_back_once()
    {
        await ApplyThreeAsync();
        await _controller.UndoAsync();
        Assert.Equal(new CheckState.Undone(), _controller.State);
        await _controller.UndoAsync();
        Assert.Equal(1, _replacer.Undone);
    }

    private static readonly Dictionary<int, string> Edits = new() { [0] = "arvan", [1] = "et,", [2] = "Tamme" };

    /// <summary>The same three suggestions, which can also be applied one by one.</summary>
    private static CorrectionResult Separate =>
        Three with
        {
            Applier = accepted =>
                string.Join(' ', Three.Original.Split(' ').Select((word, i) => accepted.Contains(i) ? Edits[i] : word)),
        };

    [Fact]
    public async Task Suggestions_can_be_applied_one_by_one_and_taken_back_together()
    {
        Allow();
        _corrector.Next = Separate;
        await _controller.CheckAsync();
        await _controller.ApplySuggestionAsync(1);
        Assert.Equal(("arvann et Tamm", true), (_replacer.Expected, _replacer.KeepSelected));
        Assert.Equal(["arvann", "Tamm"], _controller.Suggestions.Select(shown => shown.Suggestion.Before));
        Assert.Equal("arvan et, Tamme", _controller.CorrectedText);
        Assert.False(_controller.CanUndo);

        await _controller.ApplySuggestionAsync(1);
        Assert.Equal("arvann et, Tamm", _replacer.Expected);
        Assert.Equal([new TextChange(11, 4, "Tamme")], _replacer.Changes);

        await _controller.ApplySuggestionAsync(0);
        Assert.Equal(("arvann et, Tamme", false), (_replacer.Expected, _replacer.KeepSelected));
        Assert.Equal(new CheckState.Applied(3, CanUndo: true), _controller.State);
        await _controller.UndoAsync();
        Assert.Equal(3, _replacer.UndoneChanges);
    }

    [Fact]
    public async Task The_rest_can_be_applied_together_without_dismissed_ones()
    {
        Allow();
        _corrector.Next = Separate;
        await _controller.CheckAsync();
        _controller.DismissSuggestion(0);
        await _controller.ApplySuggestionAsync(1);
        Assert.Equal(["Tamm"], _controller.Suggestions.Select(shown => shown.Suggestion.Before));
        await _controller.CheckOrApplyAsync();
        Assert.Equal("arvann et, Tamm", _replacer.Expected);
        Assert.Equal(new CheckState.Applied(2, CanUndo: true), _controller.State);
    }

    [Fact]
    public async Task Applied_corrections_can_be_taken_back_after_dismissing_the_rest()
    {
        Allow();
        _corrector.Next = Separate;
        await _controller.CheckAsync();
        await _controller.ApplySuggestionAsync(0);
        _controller.DismissSuggestion(0);
        _controller.DismissSuggestion(1);
        Assert.Contains("on tekstis", Presentation.For(_controller.State, 0).Detail);
        Assert.True(_controller.CanUndo);
        await _controller.UndoAsync();
        Assert.Equal(new CheckState.Undone(), _controller.State);
    }

    [Fact]
    public async Task A_failed_correction_keeps_the_other_suggestions_and_the_undo()
    {
        Allow();
        _corrector.Next = Separate;
        await _controller.CheckAsync();
        await _controller.ApplySuggestionAsync(0);
        _controller.DismissSuggestion(0);
        _replacer.Problem = SelectionProblem.TextChanged;
        await _controller.ApplySuggestionAsync(1);
        Assert.Equal(["Tamm"], _controller.Suggestions.Select(shown => shown.Suggestion.Before));
        Assert.Contains("vali sama tekst", Presentation.For(_controller.State, 1).Detail);

        _replacer.Problem = null;
        await _controller.ApplySuggestionAsync(0);
        Assert.Equal("arvan et Tamm", _replacer.Expected);
        await _controller.UndoAsync();
        Assert.Equal(2, _replacer.UndoneChanges);
    }

    [Fact]
    public async Task The_shortcut_without_a_selection_keeps_the_suggestions_and_the_undo()
    {
        Allow();
        _corrector.Next = Separate;
        await _controller.CheckAsync();
        await _controller.ApplySuggestionAsync(0);
        _replacer.Problem = SelectionProblem.NoSelection;
        await _controller.CheckOrApplyAsync();
        Assert.Equal(2, _controller.Suggestions.Count);
        Assert.Contains("vali sama tekst", Presentation.For(_controller.State, 2).Detail);
        Assert.Single(_corrector.Texts);

        _replacer.Problem = null;
        await _controller.CheckOrApplyAsync();
        await _controller.UndoAsync();
        Assert.Equal(3, _replacer.UndoneChanges);
    }

    [Fact]
    public async Task A_partly_made_correction_is_not_offered_again()
    {
        Allow();
        _corrector.Next = Separate;
        await _controller.CheckAsync();
        _replacer.Problem = SelectionProblem.PartlyChanged;
        await _controller.ApplySuggestionAsync(0);
        Assert.Equal(new CheckState.Blocked(SelectionProblem.PartlyChanged), _controller.State);
    }

    [Fact]
    public async Task The_user_is_asked_to_select_the_text_again_when_the_selection_is_lost()
    {
        Allow();
        _corrector.Next = Separate;
        _replacer.LosesSelection = true;
        await _controller.CheckAsync();
        await _controller.ApplySuggestionAsync(0);
        Assert.Equal(2, _controller.Suggestions.Count);
        Assert.Contains("vali sama tekst", Presentation.For(_controller.State, 2).Detail);
    }

    [Fact]
    public async Task The_other_suggestions_stay_visible_while_one_is_applied()
    {
        Allow();
        _corrector.Next = Separate;
        await _controller.CheckAsync();
        _replacer.Pending = new TaskCompletionSource();
        var applying = _controller.ApplySuggestionAsync(0);
        Assert.IsType<CheckState.Applying>(_controller.State);
        Assert.Equal(2, _controller.Suggestions.Count);
        Assert.False(_controller.CanApply);
        _replacer.Pending.SetResult();
        await applying;
        Assert.True(_controller.CanApply);
    }

    [Fact]
    public async Task Undo_is_forgotten_when_the_result_is_closed()
    {
        await ApplyThreeAsync();
        _controller.Dismiss();
        await _controller.UndoAsync();
        Assert.Equal(0, _replacer.Undone);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_closed_change_still_delays_the_next_check(bool isUndo)
    {
        var pending = new TaskCompletionSource();
        Task changing;
        if (isUndo)
        {
            await ApplyThreeAsync();
            _replacer.PendingUndo = pending;
            changing = _controller.UndoAsync();
        }
        else
        {
            _replacer.Pending = pending;
            changing = ApplyThreeAsync();
        }

        _controller.Dismiss();
        var reads = _reader.Reads;
        await _controller.CheckAsync();
        Assert.Equal(reads, _reader.Reads);

        pending.SetResult();
        await changing;
        Assert.Equal(new CheckState.Ready(), _controller.State);
        await _controller.CheckAsync();
        Assert.Equal(reads + 1, _reader.Reads);
    }

    [Fact]
    public async Task Undo_is_offered_only_when_it_is_safe()
    {
        _replacer.CanUndo = false;
        await ApplyThreeAsync();
        Assert.Equal(new CheckState.Applied(1, CanUndo: false), _controller.State);
        Assert.Contains("Ctrl + Z", Presentation.For(_controller.State).Detail);
        await _controller.UndoAsync();
        Assert.Equal(0, _replacer.Undone);
    }

    [Fact]
    public async Task Failed_undo_is_reported()
    {
        await ApplyThreeAsync();
        _replacer.UndoProblem = SelectionProblem.CannotUndo;
        await _controller.UndoAsync();
        Assert.Equal(new CheckState.Blocked(SelectionProblem.CannotUndo), _controller.State);
    }

    [Fact]
    public async Task Shortcut_checks_first_and_then_applies()
    {
        Allow();
        _corrector.Next = Three;
        await _controller.CheckOrApplyAsync();
        Assert.IsType<CheckState.Corrected>(_controller.State);
        Assert.Null(_replacer.Expected);
        await _controller.CheckOrApplyAsync();
        Assert.IsType<CheckState.Applied>(_controller.State);
    }

    [Fact]
    public async Task Shortcut_checks_a_newly_selected_text()
    {
        Allow();
        _corrector.Next = Three;
        await _controller.CheckOrApplyAsync();
        _replacer.Problem = SelectionProblem.TextChanged;
        await _controller.CheckOrApplyAsync();
        Assert.IsType<CheckState.Corrected>(_controller.State);
        Assert.Equal(2, _corrector.Texts.Count);
    }

    [Fact]
    public async Task Shortcut_checks_the_whole_field_when_the_selection_is_gone()
    {
        Allow();
        _corrector.Next = Three;
        await _controller.CheckOrApplyAsync();
        _reader.HasSelection = false;
        _replacer.Problem = SelectionProblem.NoSelection;
        await _controller.CheckOrApplyAsync();
        Assert.Equal(["Tere", "kogu Tere"], _corrector.Texts);
        Assert.True(Assert.IsType<CheckState.Corrected>(_controller.State).IsWholeField);
    }

    [Fact]
    public async Task Shortcut_never_gives_consent()
    {
        await _controller.CheckOrApplyAsync();
        await _controller.CheckOrApplyAsync();
        Assert.IsType<CheckState.CorrectionConsentRequired>(_controller.State);
        Assert.False(_settings.Current.AllowCorrections);
        Assert.Empty(_corrector.Texts);
    }

    [Fact]
    public async Task Selected_images_are_not_text()
    {
        Allow();
        _reader.Text = "\uFFFC \uFFFC";
        await _controller.CheckAsync();
        Assert.Equal(new CheckState.Blocked(SelectionProblem.NoSelection), _controller.State);
        Assert.Empty(_corrector.Texts);

        _reader.Text = "Tere\uFFFCMari";
        await _controller.CheckAsync();
        Assert.Equal(["Tere\nMari"], _detector.Texts);
    }

    private async Task ApplyThreeAsync()
    {
        Allow();
        _corrector.Next = Three;
        await _controller.CheckAsync();
        await _controller.ApplyAsync();
    }

    private void Allow() => _settings.Save(_settings.Current with { AllowCorrections = true, AllowWholeField = true });

    private sealed class FakeReader : ISelectionReader
    {
        public string Text { get; set; } = "Tere";
        public int Reads { get; private set; }
        public Action? OnRead { get; set; }
        public TaskCompletionSource<string>? Pending { get; set; }

        public Task<string> ReadAsync(CancellationToken cancellation, int maximumLength = SelectedTextReader.MaximumLength)
        {
            Reads++;
            OnRead?.Invoke();
            return HasSelection
                ? Pending?.Task ?? Task.FromResult(Text)
                : throw new SelectionException(SelectionProblem.NoSelection);
        }

        public bool HasSelection { get; set; } = true;

        public Task<string> ReadFieldAsync(CancellationToken cancellation, int maximumLength = SelectedTextReader.MaximumLength) =>
            Task.FromResult("kogu " + Text);
    }

    private sealed class FakeDetector : ILanguageDetector
    {
        public List<string> Texts { get; } = [];
        public Action? OnDetect { get; set; }
        public LanguageVerdict Verdict { get; set; } = LanguageVerdict.Estonian;

        public Task<LanguageVerdict> DetectAsync(string text, CancellationToken cancellation)
        {
            Texts.Add(text);
            OnDetect?.Invoke();
            return Task.FromResult(Verdict);
        }
    }

    private sealed class FakeCorrector : ICorrector
    {
        public static readonly CorrectionResult Result = new([new Suggestion("a", "b", "c")], "b");
        public List<string> Texts { get; } = [];
        public ServiceFailure? Failure { get; set; }
        public TaskCompletionSource<CorrectionResult>? Pending { get; set; }

        public Task<CorrectionResult> CorrectAsync(string text, CancellationToken cancellation)
        {
            Texts.Add(text);
            return Failure is { } failure
                ? throw new ServiceException(failure)
                : Pending?.Task ?? Task.FromResult(Next ?? Result);
        }

        public CorrectionResult? Next { get; set; }
    }

    private sealed class FakeReplacer : ITextReplacer
    {
        public string? Expected { get; private set; }
        public IReadOnlyList<TextChange>? Changes { get; private set; }
        public SelectionProblem? Problem { get; set; }
        public TaskCompletionSource? Pending { get; set; }

        public SelectionProblem? UndoProblem { get; set; }
        public TaskCompletionSource? PendingUndo { get; set; }
        public bool CanUndo { get; set; } = true;
        public int Undone { get; private set; }

        public bool KeepSelected { get; private set; }

        public bool IsWholeField { get; private set; }

        public bool LosesSelection { get; set; }

        public async Task<Replacement> ReplaceAsync(
            string expectedText,
            IReadOnlyList<TextChange> changes,
            bool keepSelected,
            bool isWholeField,
            CancellationToken cancellation
        )
        {
            IsWholeField = isWholeField;
            (Expected, Changes, KeepSelected) = (expectedText, changes, keepSelected);
            if (Problem is { } problem)
            {
                throw new SelectionException(problem);
            }

            await (Pending?.Task ?? Task.CompletedTask);
            return new Replacement(CanUndo ? new FakeUndo(this, changes.Count) : null, keepSelected && !LosesSelection);
        }

        public int UndoneChanges { get; private set; }

        private sealed class FakeUndo(FakeReplacer replacer, int changes) : ITextUndo
        {
            private int Changes => changes;

            public Task RunAsync()
            {
                replacer.Undone++;
                replacer.UndoneChanges = changes;
                return replacer.UndoProblem is { } problem
                    ? throw new SelectionException(problem)
                    : replacer.PendingUndo?.Task ?? Task.CompletedTask;
            }

            public ITextUndo Including(ITextUndo previous) =>
                new FakeUndo(replacer, changes + ((FakeUndo)previous).Changes);
        }
    }
}
