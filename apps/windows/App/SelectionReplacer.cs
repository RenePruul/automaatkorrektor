using System.Globalization;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>
/// Puts corrections into the selected text after reading it again. Plain text editors get the
/// whole selection in one step, so that one undo restores it. Browsers and Google Docs get each
/// changed word separately, so that the formatting of the rest stays.
/// </summary>
internal sealed class SelectionReplacer(
    ISelectionReader reader,
    ClipboardPaster paster,
    Func<CancellationToken, Task<bool>> isGoogleDocsFocused
) : ITextReplacer
{
    private static readonly TimeSpan EditorTimeout = TimeSpan.FromSeconds(2);

    public async Task<Func<Task>?> ReplaceAsync(string expectedText, IReadOnlyList<TextChange> changes, CancellationToken cancellation)
    {
        string current;
        try
        {
            current = await reader.ReadAsync(cancellation);
        }
        catch (SelectionException error)
            when (error.Problem is SelectionProblem.NoSelection or SelectionProblem.ReselectionNeeded)
        {
            throw new SelectionException(SelectionProblem.TextChanged);
        }

        if (current != expectedText)
        {
            throw new SelectionException(SelectionProblem.TextChanged);
        }

        var corrected =
            TextChange.ApplyAll(expectedText, changes) ?? throw new SelectionException(SelectionProblem.Unavailable);
        var window = NativeMethods.GetForegroundWindow();
        var isGoogleDocs = await isGoogleDocsFocused(cancellation);
        cancellation.ThrowIfCancellationRequested();

        // From here on the text may change, so the work is no longer cancellable.
        return await Task.Run(
            () =>
            {
                try
                {
                    if (isGoogleDocs)
                    {
                        paster.Paste(window, KeyboardSteps(expectedText, changes));
                        return KeyboardUndo(window, corrected, changes);
                    }

                    return ReplaceInField(window, expectedText, changes, corrected);
                }
                catch (Exception error) when (error is not SelectionException)
                {
                    // UI Automation fails in many ways when the page changes; nothing has been pasted then.
                    throw new SelectionException(SelectionProblem.Unavailable);
                }
            },
            CancellationToken.None
        );
    }

    /// <summary>
    /// Selects each change with the arrow keys, counting from the start of the selection, and checks
    /// what was selected by copying it. For editors that do not show their text to other programs.
    /// Counting from the start matters: a copied selection may end with a line break that the caret
    /// cannot move past.
    /// </summary>
    private List<PasteStep> KeyboardSteps(string expectedText, IReadOnlyList<TextChange> changes)
    {
        const ushort Left = 0x25;
        const ushort Right = 0x27;
        int? caret = null; // In key presses from the start of the selection, in the text as it is now.
        var shift = 0; // How much the changes made so far moved the text after them.
        return
        [
            .. changes
                .OrderBy(change => change.Start)
                .Select(change => new PasteStep(
                    () =>
                    {
                        if (caret is null)
                        {
                            ClipboardPaster.PressArrow(Left, 1, withShift: false); // To the start of the selection.
                            caret = 0;
                        }

                        var wanted = expectedText.Substring(change.Start, change.Length);
                        var start = Presses(expectedText[..change.Start]) + shift;
                        var length = Presses(wanted);
                        if (start < caret)
                        {
                            throw new SelectionException(SelectionProblem.CannotReplace);
                        }

                        ClipboardPaster.PressArrow(Right, start - caret.Value, withShift: false);
                        ClipboardPaster.PressArrow(Right, length, withShift: true);
                        if (paster.CopySelection() != wanted.Replace("\r\n", "\n"))
                        {
                            throw new SelectionException(SelectionProblem.CannotReplace);
                        }

                        var inserted = Presses(change.Text);
                        caret = start + inserted;
                        shift += inserted - length;
                    },
                    change.Text
                )),
        ];
    }

    /// <summary>
    /// Undoes the changes of <see cref="KeyboardSteps"/>. The editor does not show its text, so
    /// the text before the caret tells whether the user has typed anything meanwhile.
    /// </summary>
    private Func<Task>? KeyboardUndo(IntPtr window, string corrected, IReadOnlyList<TextChange> changes)
    {
        const int MaximumTail = 20;
        var last = changes.MaxBy(change => change.Start)!;
        var end = last.End + changes.Sum(change => change.Text.Length - change.Length);
        var line = corrected[(corrected.LastIndexOfAny(['\r', '\n'], Math.Max(end - 1, 0), end) + 1)..end];
        var characters = new StringInfo(line);
        var count = Math.Min(characters.LengthInTextElements, MaximumTail);
        if (count == 0)
        {
            return null;
        }

        var tail = characters.SubstringByTextElements(characters.LengthInTextElements - count);
        return () =>
            Task.Run(() =>
            {
                var done = 0;
                try
                {
                    ClipboardPaster.WaitForModifierRelease();
                    if (NativeMethods.GetForegroundWindow() != window || !paster.IsCaretAfter(tail, count))
                    {
                        throw new SelectionException(SelectionProblem.CannotUndo);
                    }

                    for (; done < changes.Count; done++)
                    {
                        ClipboardPaster.PressUndo(window);
                        Thread.Sleep(150);
                    }
                }
                catch (Exception)
                {
                    throw new SelectionException(done == 0 ? SelectionProblem.CannotUndo : SelectionProblem.PartlyUndone);
                }
            });
    }

    /// <summary>How many arrow key presses move over the text: one per character as the user sees it.</summary>
    private static int Presses(string text) => new StringInfo(text).LengthInTextElements;

    private Func<Task>? ReplaceInField(
        IntPtr window,
        string expectedText,
        IReadOnlyList<TextChange> changes,
        string corrected
    )
    {
        AutomationElement element;
        TextPatternRange selection;
        try
        {
            element = AutomationElement.FocusedElement;
            selection =
                element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)
                && ((TextPattern)pattern).GetSelection() is [var range]
                    ? range
                    : throw new SelectionException(SelectionProblem.TextChanged);
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException)
        {
            throw new SelectionException(SelectionProblem.Unavailable);
        }

        var before = FieldUndo.ReadAll(element);
        if (TryReplaceInEditor(element, corrected))
        {
            return UndoFor(steps: 1);
        }

        var read = SelectionPieces.Read(selection, -1);
        if (read.Text != expectedText)
        {
            throw new SelectionException(SelectionProblem.TextChanged);
        }

        // Without exact ranges, pasting the whole selection would lose its formatting.
        var ranges = Locate(read.Pieces, expectedText, changes);
        var steps = ranges is null
            ? KeyboardSteps(expectedText, changes)
            : changes
                .Zip(ranges)
                .OrderByDescending(pair => pair.First.Start) // Later changes first keep earlier positions valid.
                .Select(pair => new PasteStep(() => SelectExactly(pair.Second, expectedText, pair.First), pair.First.Text))
                .ToList();
        paster.Paste(window, steps);
        return UndoFor(steps.Count);

        Func<Task>? UndoFor(int steps) =>
            before is not null && FieldUndo.WaitForChange(element, before, settledReads: 4) is { } after
                ? FieldUndo.Create(window, before, after, steps)
                : null;
    }

    /// <summary>Windows edit controls replace their selection as one step that Ctrl+Z undoes.</summary>
    private static bool TryReplaceInEditor(AutomationElement element, string corrected)
    {
        var current = element.Current;
        var isEditor =
            current.NativeWindowHandle != 0
            && (current.ClassName == "Edit" || current.ClassName.StartsWith("RichEdit", StringComparison.Ordinal));
        if (!isEditor)
        {
            return false;
        }

        const uint AbortIfHung = 2;
        var sent = NativeMethods.SendMessageTimeout(
            new IntPtr(current.NativeWindowHandle),
            NativeMethods.EmReplaceSel,
            new IntPtr(1), // The change can be undone.
            corrected,
            AbortIfHung,
            (uint)EditorTimeout.TotalMilliseconds,
            out _
        );
        return sent != IntPtr.Zero ? true : throw new SelectionException(SelectionProblem.Unavailable);
    }

    /// <summary>
    /// Finds the range of every change inside the selection. Null when any of them cannot be found
    /// exactly, for example because the application counts line breaks differently.
    /// </summary>
    private static List<TextPatternRange>? Locate(
        IReadOnlyList<SelectionPiece> pieces,
        string expectedText,
        IReadOnlyList<TextChange> changes
    )
    {
        try
        {
            var ranges = new List<TextPatternRange>();
            foreach (var change in changes)
            {
                if (change.Length == 0)
                {
                    return null;
                }

                // A change across the line breaks between pieces cannot be selected exactly.
                var piece = pieces.LastOrDefault(piece => piece.Offset <= change.Start);
                if (piece is null || change.End > piece.Offset + piece.Length)
                {
                    return null;
                }

                var start = change.Start - piece.Offset;
                var range = piece.Range.Clone();
                range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
                if (start > 0 && range.Move(TextUnit.Character, start) != start)
                {
                    return null;
                }

                var length = range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, change.Length);
                if (length != change.Length || range.GetText(-1) != expectedText.Substring(change.Start, change.Length))
                {
                    return null;
                }

                ranges.Add(range);
            }

            return ranges;
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static void SelectExactly(TextPatternRange range, string expectedText, TextChange change)
    {
        if (range.GetText(-1) != expectedText.Substring(change.Start, change.Length))
        {
            throw new SelectionException(SelectionProblem.TextChanged);
        }

        range.Select();
        Thread.Sleep(30); // The browser moves its selection asynchronously.
    }
}
