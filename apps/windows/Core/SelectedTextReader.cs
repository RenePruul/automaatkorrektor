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

public sealed class SelectionException(SelectionProblem problem) : Exception(problem.ToString())
{
    public SelectionProblem Problem { get; } = problem;
}

public interface ISelectionReader
{
    Task<string> ReadAsync(CancellationToken cancellation);
}

/// <summary>Puts corrections into the application that holds the selected text.</summary>
public interface ITextReplacer
{
    /// <summary>
    /// Makes <paramref name="changes"/>, positioned in <paramref name="expectedText"/>, after
    /// checking that exactly that text is still selected.
    /// </summary>
    /// <returns>Takes all the changes back, or null when that cannot be done safely.</returns>
    /// <exception cref="SelectionException">Nothing was changed, or the text changed meanwhile.</exception>
    Task<Func<Task>?> ReplaceAsync(string expectedText, IReadOnlyList<TextChange> changes, CancellationToken cancellation);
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

    public async Task<string> ReadAsync(CancellationToken cancellation)
    {
        // A hung target application must not block the caller, so use a dedicated thread.
        var read = Task.Factory.StartNew(
            Read,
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
            throw new SelectionException(SelectionProblem.Unavailable);
        }
    }

    private string Read()
    {
        var element = focusedElement();
        Require(element is not null, SelectionProblem.UnsupportedField);
        Require(element!.IsSupportedApplication, SelectionProblem.UnsupportedApplication);
        Require(!element.IsElevated, SelectionProblem.ElevatedApplication);
        Require(!element.IsPassword, SelectionProblem.PasswordField);
        Require(element.IsFocusedTextField, SelectionProblem.UnsupportedField);

        var range = element.GetSelection();
        Require(range is { IsEmpty: false }, SelectionProblem.NoSelection);
        Require(!range!.IsReadOnly, SelectionProblem.UnsupportedField);

        var text = range.GetText(MaximumLength + 1);
        Require(text.Length <= MaximumLength, SelectionProblem.TooLong);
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
