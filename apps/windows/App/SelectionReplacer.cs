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

    public async Task<Replacement> ReplaceAsync(
        string expectedText,
        IReadOnlyList<TextChange> changes,
        bool keepSelected,
        bool isWholeField,
        CancellationToken cancellation
    )
    {
        string current;
        try
        {
            // Earlier corrections may have made the text longer than what can be checked at once.
            var maximumLength = Math.Max(SelectedTextReader.MaximumLength, expectedText.Length);
            current = isWholeField
                ? await reader.ReadFieldAsync(cancellation, maximumLength)
                : await reader.ReadAsync(cancellation, maximumLength);
        }
        catch (SelectionException error)
            when (error.Problem is SelectionProblem.TooLong || (isWholeField && error.Problem is SelectionProblem.NoSelection))
        {
            throw new SelectionException(SelectionProblem.TextChanged);
        }

        if (!FieldText.IsSame(current, expectedText))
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
                        var steps = KeyboardSteps(expectedText, changes, out var restoreSelection);
                        try
                        {
                            paster.Paste(window, steps);
                        }
                        catch (SelectionException error) when (error.Problem != SelectionProblem.PartlyChanged)
                        {
                            restoreSelection(window);
                            throw;
                        }

                        var end = Presses(corrected[..EndOfLastChange(changes)]);
                        var isSelected = keepSelected && SelectWithKeyboard(window, corrected, end);
                        var undo = KeyboardUndo(window, expectedText, corrected, changes, isSelected);
                        return new Replacement(undo, isSelected);
                    }

                    return ReplaceInField(window, expectedText, changes, corrected, keepSelected, isWholeField);
                }
                catch (Exception error) when (error is not SelectionException)
                {
                    // UI Automation fails in many ways when the page changes; nothing has been pasted then.
                    throw new SelectionException(SelectionProblem.Unavailable, error);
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
    /// <param name="restoreSelection">Selects the whole text again after the first step failed.</param>
    private List<PasteStep> KeyboardSteps(
        string expectedText,
        IReadOnlyList<TextChange> changes,
        out Action<IntPtr> restoreSelection
    )
    {
        const ushort Left = 0x25;
        const ushort Right = 0x27;
        int? caret = null; // In key presses from the start of the selection, in the text as it is now.
        var shift = 0; // How much the changes made so far moved the text after them.
        (int Start, int Length)? selected = null;
        restoreSelection = window =>
        {
            if (selected is not { } word || NativeMethods.GetForegroundWindow() != window)
            {
                return; // Nothing has been moved, or the keys would go elsewhere.
            }

            ClipboardPaster.PressArrow(Left, word.Length > 0 ? 1 : 0, withShift: false); // To the start of the word.
            SelectWithKeyboard(window, expectedText, word.Start);
        };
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
                        selected = (start, length);
                        if (!FieldText.IsSame(paster.CopySelection(), wanted.Replace("\r\n", "\n")))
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
    /// <param name="isSelected">The corrected text is selected; otherwise the caret is after the last change.</param>
    private TextUndo? KeyboardUndo(
        IntPtr window,
        string original,
        string corrected,
        IReadOnlyList<TextChange> changes,
        bool isSelected
    )
    {
        const int MaximumTail = 20;
        var end = EndOfLastChange(changes);
        var line = corrected[(corrected.LastIndexOfAny(['\r', '\n'], Math.Max(end - 1, 0), end) + 1)..end];
        var characters = new StringInfo(line);
        var count = Math.Min(characters.LengthInTextElements, MaximumTail);
        if (count == 0 && !isSelected)
        {
            return null;
        }

        var tail = isSelected ? "" : characters.SubstringByTextElements(characters.LengthInTextElements - count);
        return new TextUndo(
            window,
            original,
            corrected,
            [.. changes.OrderBy(change => change.Start).Select(change => original.Substring(change.Start, change.Length))],
            undo =>
            {
                var done = 0;
                try
                {
                    ClipboardPaster.WaitForModifierRelease();
                    if (
                        NativeMethods.GetForegroundWindow() != window
                        || !(isSelected ? paster.IsSelected(corrected) : paster.IsCaretAfter(tail, count))
                    )
                    {
                        throw new SelectionException(SelectionProblem.CannotUndo);
                    }

                    foreach (var replaced in undo.Replaced.Reverse())
                    {
                        ClipboardPaster.PressUndo(window);
                        Thread.Sleep(150);

                        // The editor selects what it brought back. Anything else was the user's own
                        // work between two corrections, so it is put back.
                        if (replaced.Length > 0 && !paster.IsSelected(replaced))
                        {
                            ClipboardPaster.PressRedo(window);
                            throw new SelectionException(SelectionProblem.CannotUndo);
                        }

                        done++;
                    }
                }
                catch (Exception error)
                {
                    throw new SelectionException(
                        done == 0 ? SelectionProblem.CannotUndo : SelectionProblem.PartlyUndone,
                        error
                    );
                }
            }
        );
    }

    /// <summary>Selects the text again when the caret is <paramref name="caret"/> key presses from its start.</summary>
    /// <returns>False when exactly that text could not be selected; the caret then stays where it was.</returns>
    private bool SelectWithKeyboard(IntPtr window, string text, int caret)
    {
        const int MaximumPresses = 2_000;
        const ushort Left = 0x25;
        const ushort Right = 0x27;
        var length = Presses(text);
        if (length > MaximumPresses || NativeMethods.GetForegroundWindow() != window)
        {
            return false;
        }

        ClipboardPaster.PressArrow(Left, caret, withShift: false);
        ClipboardPaster.PressArrow(Right, length, withShift: true);
        Thread.Sleep(100 + length / 2); // The editor works through the key presses one by one.
        if (IsSelected())
        {
            return true;
        }

        Thread.Sleep(500);
        if (IsSelected())
        {
            return true;
        }

        ClipboardPaster.PressArrow(Left, 1, withShift: false); // To the start of the selection.
        ClipboardPaster.PressArrow(Right, caret, withShift: false);
        return false;

        bool IsSelected()
        {
            try
            {
                return paster.IsSelected(text);
            }
            catch (SelectionException)
            {
                return false; // The clipboard is busy. The correction itself has been made.
            }
        }
    }

    /// <summary>Where the last change ends in the corrected text.</summary>
    private static int EndOfLastChange(IReadOnlyList<TextChange> changes) =>
        changes.Max(change => change.End) + changes.Sum(change => change.Text.Length - change.Length);

    /// <summary>How many arrow key presses move over the text: one per character as the user sees it.</summary>
    private static int Presses(string text) => new StringInfo(text).LengthInTextElements;

    private Replacement ReplaceInField(
        IntPtr window,
        string expectedText,
        IReadOnlyList<TextChange> changes,
        string corrected,
        bool keepSelected,
        bool isWholeField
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
            throw new SelectionException(SelectionProblem.Unavailable, error);
        }

        var before = FieldText.ReadAll(element);
        var (textBefore, textAfter) = LengthsAround(element, selection);
        var caret = CaretPlace.At(selection, textBefore);
        if (isWholeField)
        {
            selection = ((TextPattern)element.GetCurrentPattern(TextPattern.Pattern)).DocumentRange;
        }

        IReadOnlyList<SelectionPiece> pieces = [];
        if (isWholeField && IsEditor(element))
        {
            ReplacePartInEditor(element, selection, caret, expectedText, corrected);
            return Finish(UndoInEditor);
        }

        if (TryReplaceInEditor(element, corrected))
        {
            return Finish(UndoInEditor);
        }

        var read = SelectionPieces.Read(selection, -1);
        if (!FieldText.IsSame(read.Text, expectedText))
        {
            throw new SelectionException(SelectionProblem.TextChanged);
        }

        pieces = read.Pieces;

        // Without exact ranges, pasting the whole selection would lose its formatting.
        var ranges = Locate(read.Pieces, expectedText, changes);
        if (isWholeField && ranges is null && !FieldText.Select(element, selection))
        {
            FieldText.TrySetCaret(element, caret);
            throw new SelectionException(SelectionProblem.CannotReplace);
        }

        // Later changes first keep earlier positions valid.
        List<TextChange> inOrder =
        [
            .. ranges is null
                ? changes.OrderBy(change => change.Start)
                : changes.OrderByDescending(change => change.Start),
        ];
        var done = 0;
        var steps = ranges is null
            ? KeyboardSteps(expectedText, changes, out _)
            : changes
                .Zip(ranges)
                .OrderByDescending(pair => pair.First.Start)
                .Select(pair => new PasteStep(() => SelectExactly(element, pair.Second, expectedText, pair.First), pair.First.Text))
                .ToList();
        try
        {
            paster.Paste(window, [.. steps.Select(Checked)]);
        }
        catch (SelectionException error) when (isWholeField || error.Problem != SelectionProblem.PartlyChanged)
        {
            // Looking for a word moved the selection.
            _ = isWholeField
                ? FieldText.TrySetCaret(element, CaretAfter(inOrder.Take(done)))
                : FieldText.TrySelect(element, textBefore, textAfter, expectedText);
            throw;
        }

        return Finish(undo => FieldText.PressUndo(undo.Window, undo.Before, undo.After, undo.Replaced.Count));

        PasteStep Checked(PasteStep step)
        {
            string? previous = null;
            return step with
            {
                Select = () =>
                {
                    step.Select?.Invoke();
                    previous = FieldText.ReadAll(element);
                },
                Check = () =>
                {
                    if (previous is not null && WholeText(done) is { } earlier && WholeText(done + 1) is { } expected)
                    {
                        FieldText.RequireChange(window, element, previous, earlier, expected);
                    }

                    done++;
                },
            };
        }

        // What the field should hold after the first changes; null when that is not known.
        string? WholeText(int made)
        {
            var (first, last) = isWholeField ? (0, 0) : (textBefore, textAfter);
            if (before is null || first < 0 || last < 0 || first + last > before.Length)
            {
                return null;
            }

            var (start, end) = (before[..first], before[^last..]);
            return PasteCheck.Words(start + expectedText + end) == PasteCheck.Words(before)
                ? start + TextChange.ApplyAll(expectedText, [.. inOrder.Take(made)]) + end
                : null;
        }

        // Changes before the caret move it along with the text around it.
        CaretPlace CaretAfter(IEnumerable<TextChange> made) =>
            caret.Offset < 0
                ? caret
                : caret with
                {
                    Offset =
                        caret.Offset
                        + made.Where(change => change.End - AddedBreaks(pieces, change.End) <= caret.Offset)
                            .Sum(change => change.Text.Length - change.Length),
                };

        Replacement Finish(Action<TextUndo> run)
        {
            var after = before is null ? null : FieldText.WaitForChange(element, before, settledReads: 4);
            if (isWholeField)
            {
                FieldText.TrySetCaret(element, CaretAfter(changes));
            }

            var isSelected = isWholeField || keepSelected && FieldText.TrySelect(element, textBefore, textAfter, corrected);

            // The change could not be waited for in a very long field, so it may not be there yet.
            var deadline = DateTime.UtcNow + EditorTimeout;
            while (keepSelected && !isSelected && before is null && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(50);
                isSelected = FieldText.TrySelect(element, textBefore, textAfter, corrected);
            }

            string[] replaced = [.. changes.Select(change => expectedText.Substring(change.Start, change.Length))];
            return new Replacement(
                before is null || after is null ? null : new TextUndo(
                        window,
                        before,
                        after,
                        replaced,
                        run,
                        isWholeField && caret.Offset >= 0 ? caret : null
                    ),
                isSelected
            );
        }
    }

    /// <summary>
    /// How many line breaks before the position were added by <see cref="SelectionPieces"/> and are
    /// not in the text that the field itself gives.
    /// </summary>
    private static int AddedBreaks(IReadOnlyList<SelectionPiece> pieces, int position)
    {
        var before = pieces.TakeWhile(piece => piece.Offset <= position).ToList();
        return before.Count == 0 ? 0 : before[^1].Offset - before.SkipLast(1).Sum(piece => piece.Length);
    }

    /// <summary>
    /// Replaces only the part of the text that changes. Selecting all of it could leave everything
    /// selected after a failure, and in the Notepad of Windows 11 it could add a line to the end.
    /// </summary>
    private static void ReplacePartInEditor(
        AutomationElement element,
        TextPatternRange all,
        CaretPlace caret,
        string expectedText,
        string corrected
    )
    {
        if (TextChange.Between(expectedText, corrected) is not { } change)
        {
            return;
        }

        var part = FieldText.Find(all, change.Start, change.Length);
        if (part is null || !FieldText.IsSame(part.GetText(-1), expectedText.Substring(change.Start, change.Length)))
        {
            throw new SelectionException(SelectionProblem.CannotReplace);
        }

        try
        {
            if (!FieldText.Select(element, part) || !TryReplaceInEditor(element, change.Text))
            {
                throw new SelectionException(SelectionProblem.CannotReplace);
            }
        }
        catch (Exception)
        {
            FieldText.TrySetCaret(element, caret);
            throw;
        }
    }

    /// <summary>How much text the field has before and after the selection; -1 when that is unknown.</summary>
    private static (int Before, int After) LengthsAround(AutomationElement element, TextPatternRange selection)
    {
        try
        {
            var last = SelectionPieces.Read(selection, -1).Pieces[^1].Range; // Ends where the selection really ends.
            var all = ((TextPattern)element.GetCurrentPattern(TextPattern.Pattern)).DocumentRange;
            var before = all.Clone();
            before.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection, TextPatternRangeEndpoint.Start);
            var after = all.Clone();
            after.MoveEndpointByRange(TextPatternRangeEndpoint.Start, last, TextPatternRangeEndpoint.End);
            return (before.GetText(-1).Length, after.GetText(-1).Length);
        }
        catch (Exception)
        {
            return (-1, -1); // The correction itself does not need this.
        }
    }

    /// <summary>
    /// Puts the earlier text back as a new change, because plain edit controls remember only one
    /// step for Ctrl+Z, and corrections may have been made one by one.
    /// </summary>
    private static void UndoInEditor(TextUndo undo)
    {
        var element = AutomationElement.FocusedElement;
        var change = TextChange.Between(undo.After, undo.Before);
        if (
            change is null
            || NativeMethods.GetForegroundWindow() != undo.Window
            || FieldText.ReadAll(element) != undo.After
            || !FieldText.TrySelect(
                element,
                change.Start,
                undo.After.Length - change.End,
                undo.After.Substring(change.Start, change.Length)
            )
            || !TryReplaceInEditor(element, change.Text)
        )
        {
            throw new SelectionException(SelectionProblem.CannotUndo);
        }

        if (FieldText.WaitForChange(element, undo.After, settledReads: 1) != undo.Before)
        {
            throw new SelectionException(SelectionProblem.PartlyUndone);
        }
    }

    private static bool IsEditor(AutomationElement element)
    {
        var current = element.Current;
        return current.NativeWindowHandle != 0
            && (current.ClassName == "Edit" || current.ClassName.StartsWith("RichEdit", StringComparison.Ordinal));
    }

    /// <summary>Windows edit controls replace their selection as one step that Ctrl+Z undoes.</summary>
    private static bool TryReplaceInEditor(AutomationElement element, string corrected)
    {
        if (!IsEditor(element))
        {
            return false;
        }

        const uint AbortIfHung = 2;
        var sent = NativeMethods.SendMessageTimeout(
            new IntPtr(element.Current.NativeWindowHandle),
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

                var range = FieldText.Find(piece.Range, change.Start - piece.Offset, change.Length);
                if (range is null || !FieldText.IsSame(range.GetText(-1), expectedText.Substring(change.Start, change.Length)))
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

    private static void SelectExactly(AutomationElement element, TextPatternRange range, string expectedText, TextChange change)
    {
        if (!FieldText.IsSame(range.GetText(-1), expectedText.Substring(change.Start, change.Length)))
        {
            throw new SelectionException(SelectionProblem.TextChanged);
        }

        if (!FieldText.Select(element, range))
        {
            throw new SelectionException(SelectionProblem.CannotReplace);
        }
    }
}
