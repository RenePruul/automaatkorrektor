using System.Windows.Automation;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <param name="Before">The text before the corrections, compared to find edits made in between.</param>
/// <param name="After">The text that the corrections left.</param>
/// <param name="Replaced">The text that each change replaced, in the order the changes were made.</param>
/// <param name="Run">Turns the text from After back into Before; called on another thread.</param>
/// <param name="Caret">Where the caret was in Before, when nothing was selected.</param>
internal sealed record TextUndo(
    IntPtr Window,
    string Before,
    string After,
    IReadOnlyList<string> Replaced,
    Action<TextUndo> Run,
    CaretPlace? Caret = null
) : ITextUndo
{
    public Task RunAsync() =>
        Task.Run(() =>
        {
            try
            {
                Run(this);
                if (Caret is { } caret)
                {
                    // Browsers select the word that they brought back.
                    FieldText.TrySetCaret(AutomationElement.FocusedElement, caret);
                }
            }
            catch (Exception error) when (error is not SelectionException)
            {
                throw new SelectionException(SelectionProblem.CannotUndo, error);
            }
        });

    public ITextUndo? Including(ITextUndo previous) =>
        previous is TextUndo undo && undo.Window == Window && undo.After == Before
            ? this with { Before = undo.Before, Replaced = [.. undo.Replaced, .. Replaced], Caret = undo.Caret }
            : null;
}
