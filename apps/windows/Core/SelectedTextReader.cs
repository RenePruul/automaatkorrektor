namespace Automaatkorrektor.Core;

public enum SelectionProblem
{
    NoSelection,

    /// <summary>The browser did not track selections yet when the text was selected.</summary>
    ReselectionNeeded,
    TooLong,
    UnsupportedApplication,
    UnsupportedField,
    PasswordField,

    /// <summary>Copying from Google Docs is turned off in settings.</summary>
    GoogleDocsNotAllowed,
    ElevatedApplication,
    FocusChanged,

    /// <summary>The selected text is no longer the text that was checked.</summary>
    TextChanged,

    /// <summary>Only some corrections were made before something went wrong.</summary>
    PartlyChanged,

    /// <summary>The words to correct could not be selected exactly; nothing was changed.</summary>
    CannotReplace,

    /// <summary>The text was edited after the corrections, so undoing could remove the user's own work.</summary>
    CannotUndo,

    /// <summary>Undoing started, but the text did not become what it was before.</summary>
    PartlyUndone,
    Unavailable,
}

public sealed class SelectionException(SelectionProblem problem, Exception? cause = null)
    : Exception(problem.ToString(), cause)
{
    public SelectionProblem Problem { get; } = problem;
}

public interface ISelectionReader
{
    /// <param name="maximumLength">A longer text is refused.</param>
    Task<string> ReadAsync(CancellationToken cancellation, int maximumLength = SelectedTextReader.MaximumLength);

    /// <summary>Reads all text of the focused field, but only while nothing is selected in it.</summary>
    Task<string> ReadFieldAsync(CancellationToken cancellation, int maximumLength = SelectedTextReader.MaximumLength);
}

/// <summary>Takes back corrections that were put into a text.</summary>
public interface ITextUndo
{
    /// <exception cref="SelectionException">The text has changed meanwhile, or not everything was taken back.</exception>
    Task RunAsync();

    /// <summary>Takes back <paramref name="previous"/> as well; null when the text was edited in between.</summary>
    ITextUndo? Including(ITextUndo previous);
}

/// <param name="Undo">Takes all the changes back, or null when that cannot be done safely.</param>
/// <param name="IsSelected">The changed text is selected again, so that more changes can follow.</param>
public sealed record Replacement(ITextUndo? Undo, bool IsSelected);

/// <summary>Puts corrections into the application that holds the selected text.</summary>
public interface ITextReplacer
{
    /// <summary>
    /// Makes <paramref name="changes"/>, positioned in <paramref name="expectedText"/>, after
    /// checking that exactly that text is still selected.
    /// </summary>
    /// <param name="keepSelected">Selects the changed text again, so that more changes can follow.</param>
    /// <param name="isWholeField">
    /// The text is all text of the field. It is then not selected, and the caret stays in its place.
    /// </param>
    /// <exception cref="SelectionException">Nothing was changed, or the text changed meanwhile.</exception>
    Task<Replacement> ReplaceAsync(
        string expectedText,
        IReadOnlyList<TextChange> changes,
        bool keepSelected,
        bool isWholeField,
        CancellationToken cancellation
    );
}

public interface IFocusedElement
{
    int ProcessId { get; }
    bool IsSupportedApplication { get; }
    bool IsElevated { get; }
    bool IsPassword { get; }
    bool IsFocusedTextField { get; }

    /// <summary>The single selected range, or null when there is none or more than one.</summary>
    ISelectedRange? GetSelection();

    /// <summary>All text, or null when something is selected or the element is not a field for writing.</summary>
    ISelectedRange? GetAll();
    bool IsSameAs(IFocusedElement other);
}

public interface ISelectedRange
{
    bool IsEmpty { get; }
    bool IsReadOnly { get; }
    string GetText(int maximumLength);
}

/// <summary>
/// Decides whether the focused selection may be read. Everything about the target is
/// checked before its text is touched, and the target is checked again afterwards.
/// </summary>
public sealed class SelectedTextReader(Func<IFocusedElement?> focusedElement, TimeSpan? timeout = null)
    : ISelectionReader
{
    public const int MaximumLength = 10_000;
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(2);

    public Task<string> ReadAsync(CancellationToken cancellation, int maximumLength = MaximumLength) =>
        ReadAsync(element => element.GetSelection(), maximumLength, cancellation);

    public Task<string> ReadFieldAsync(CancellationToken cancellation, int maximumLength = MaximumLength) =>
        ReadAsync(element => element.GetAll(), maximumLength, cancellation);

    private async Task<string> ReadAsync(
        Func<IFocusedElement, ISelectedRange?> getRange,
        int maximumLength,
        CancellationToken cancellation
    )
    {
        // A hung target application must not block the caller, so use a dedicated thread.
        var read = Task.Factory.StartNew(
            () => Read(getRange, maximumLength),
            cancellation,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default
        );
        try
        {
            return await read.WaitAsync(_timeout, cancellation);
        }
        catch (Exception error) when (error is not (SelectionException or OperationCanceledException))
        {
            throw new SelectionException(SelectionProblem.Unavailable, error);
        }
    }

    private string Read(Func<IFocusedElement, ISelectedRange?> getRange, int maximumLength)
    {
        var element = focusedElement();
        Require(element is not null, SelectionProblem.UnsupportedField);
        Require(element!.IsSupportedApplication, SelectionProblem.UnsupportedApplication);
        Require(!element.IsElevated, SelectionProblem.ElevatedApplication);
        Require(!element.IsPassword, SelectionProblem.PasswordField);
        Require(element.IsFocusedTextField, SelectionProblem.UnsupportedField);

        var range = getRange(element);
        Require(range is { IsEmpty: false }, SelectionProblem.NoSelection);
        Require(!range!.IsReadOnly, SelectionProblem.UnsupportedField);

        var text = range.GetText(maximumLength + 1);
        Require(text.Length <= maximumLength, SelectionProblem.TooLong);
        Require(!string.IsNullOrWhiteSpace(text), SelectionProblem.NoSelection);

        var current = focusedElement();
        Require(
            current is { IsPassword: false, IsFocusedTextField: true }
                && current.ProcessId == element.ProcessId
                && current.IsSameAs(element),
            SelectionProblem.FocusChanged
        );
        return text;
    }

    private static void Require(bool condition, SelectionProblem problem)
    {
        if (!condition)
        {
            throw new SelectionException(problem);
        }
    }
}
