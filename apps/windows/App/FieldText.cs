using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <param name="Offset">How many characters are before the caret; -1 when that is unknown.</param>
/// <param name="IsParagraphStart">
/// Tells the start of a paragraph from the end of the one before it. Firefox has no line break
/// between them, so both have the same offset.
/// </param>
internal sealed record CaretPlace(int Offset, bool IsParagraphStart)
{
    public static CaretPlace At(TextPatternRange caret, int offset)
    {
        var paragraph = caret.Clone();
        paragraph.ExpandToEnclosingUnit(TextUnit.Paragraph);
        return new CaretPlace(
            offset,
            paragraph.CompareEndpoints(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.Start) == 0
        );
    }
}

/// <summary>
/// The text of a whole field, for taking corrections back only while it is exactly as they left
/// it. Otherwise that would remove what the user typed afterwards.
/// </summary>
internal static class FieldText
{
    private const int MaximumLength = 200_000;
    private static readonly TimeSpan ChangeTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PasteTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Whether the texts are the same to the user. Browsers turn non-breaking spaces, which Gmail
    /// uses a lot, into ordinary ones and back when the text next to them changes.
    /// </summary>
    public static bool IsSame(string? text, string expected) =>
        text?.Replace('\u00A0', ' ') == expected.Replace('\u00A0', ' ');

    /// <summary>All text of the field, or null when it cannot be read or is very long.</summary>
    public static string? ReadAll(AutomationElement element)
    {
        try
        {
            var text = element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)
                ? ((TextPattern)pattern).DocumentRange.GetText(MaximumLength + 1)
                : null;
            return text?.Length <= MaximumLength ? text : null;
        }
        catch (Exception error)
            when (error
                    is ElementNotAvailableException
                        or InvalidOperationException
                        or TimeoutException
                        or COMException
            )
        {
            return null;
        }
    }

    /// <summary>Waits until the field shows something other than <paramref name="previous"/> and stays so.</summary>
    /// <param name="settledReads">How many equal reads in a row show that the text has settled.</param>
    /// <returns>The new text, or null when it did not change or settle in time.</returns>
    public static string? WaitForChange(AutomationElement element, string previous, int settledReads)
    {
        var deadline = DateTime.UtcNow + ChangeTimeout;
        string? last = null;
        var equalReads = 0;
        while (DateTime.UtcNow < deadline)
        {
            var text = ReadAll(element);
            equalReads = text == last ? equalReads + 1 : 0;
            if (text is not null && text != previous && equalReads >= settledReads)
            {
                return text;
            }

            last = text;
            Thread.Sleep(40);
        }

        return null;
    }

    /// <summary>
    /// Waits until a pasted change is in the field. A web page can ignore a paste into a part that
    /// cannot be edited, such as a mention of a person, or put the text in a wrong place. The
    /// browsers do not tell which parts those are, so a wrong change is taken back.
    /// </summary>
    /// <param name="previous">The text of the field before the paste.</param>
    /// <param name="before">What it should have been, and <paramref name="after"/> what it should become.</param>
    /// <exception cref="SelectionException">CannotReplace when the text is as before, otherwise PartlyChanged.</exception>
    public static void RequireChange(IntPtr window, AutomationElement element, string previous, string before, string after)
    {
        if (after.Length > MaximumLength)
        {
            return; // The field can no longer be read.
        }

        const int SettledReads = 10;
        var deadline = DateTime.UtcNow + PasteTimeout;
        string? last = null;
        string? wrong = null; // What the paste left, before the user could type anything.
        for (var equalReads = 0; equalReads < SettledReads && DateTime.UtcNow < deadline; Thread.Sleep(40))
        {
            var text = ReadAll(element);
            if (text is not null && text != previous && PasteCheck.IsMade(before, after, text))
            {
                return;
            }

            // A change that has not come yet is waited for longer than a wrong one.
            equalReads = text == last && text != previous ? equalReads + 1 : 0;
            wrong ??= equalReads >= 2 ? text : null;
            last = text;
        }

        if (last != previous && !TryTakeBack())
        {
            throw new SelectionException(SelectionProblem.PartlyChanged);
        }

        throw new SelectionException(SelectionProblem.CannotReplace);

        // Ctrl+Z could otherwise remove what the user typed meanwhile, here or in another field.
        bool TryTakeBack()
        {
            try
            {
                if (wrong is null || ReadAll(element) != wrong || !Automation.Compare(AutomationElement.FocusedElement, element))
                {
                    return false;
                }

                ClipboardPaster.PressUndo(window);
                return IsSame(WaitForChange(element, wrong, settledReads: 2), previous);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>Selects the part with the given text before and after it.</summary>
    /// <returns>False when exactly <paramref name="expected"/> could not be selected.</returns>
    public static bool TrySelect(AutomationElement element, int textBefore, int textAfter, string expected)
    {
        if (textBefore < 0 || textAfter < 0)
        {
            return false;
        }

        try
        {
            var all = ((TextPattern)element.GetCurrentPattern(TextPattern.Pattern)).DocumentRange;
            var range = all.Clone();
            MoveTo(
                () =>
                {
                    var before = all.Clone();
                    before.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
                    return textBefore - before.GetText(-1).Length;
                },
                steps => range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, steps)
            );
            MoveTo(
                () =>
                {
                    var after = all.Clone();
                    after.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
                    return after.GetText(-1).Length - textAfter;
                },
                steps => range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, steps)
            );

            if (!IsSame(SelectionPieces.Read(range, -1).Text, expected))
            {
                return false;
            }

            return Select(element, range);
        }
        catch (Exception error)
            when (error
                    is ElementNotAvailableException
                        or InvalidOperationException
                        or ArgumentException
                        or TimeoutException
                        or COMException
            )
        {
            return false;
        }
    }

    public static bool TrySetCaret(AutomationElement element, CaretPlace caret)
    {
        if (caret.Offset < 0)
        {
            return false;
        }

        try
        {
            var all = ((TextPattern)element.GetCurrentPattern(TextPattern.Pattern)).DocumentRange;
            if (Find(all, caret.Offset, 0) is not { } place)
            {
                return false;
            }

            if (caret.IsParagraphStart && !CaretPlace.At(place, caret.Offset).IsParagraphStart)
            {
                var next = place.Clone();
                var before = all.Clone();
                if (next.Move(TextUnit.Paragraph, 1) == 1)
                {
                    next.MoveEndpointByRange(TextPatternRangeEndpoint.End, next, TextPatternRangeEndpoint.Start);
                    before.MoveEndpointByRange(TextPatternRangeEndpoint.End, next, TextPatternRangeEndpoint.Start);
                    place = before.GetText(-1).Length == caret.Offset ? next : place;
                }
            }

            return Select(element, place);
        }
        catch (Exception error)
            when (error
                    is ElementNotAvailableException
                        or InvalidOperationException
                        or ArgumentException
                        or TimeoutException
                        or COMException
            )
        {
            return false;
        }
    }

    /// <summary>
    /// Selects the range and checks that it really is selected. Chrome drops the selection when an
    /// end of the range is at the edge of the field instead of in its text, so the ends are then
    /// moved into the text.
    /// </summary>
    public static bool Select(AutomationElement element, TextPatternRange range)
    {
        var wanted = SelectionPieces.Read(range, -1).Text;
        if (TrySelectOnce(range))
        {
            return true;
        }

        if (wanted.Length == 0)
        {
            return false; // Moving the ends would select a character.
        }

        var inside = range.Clone();
        inside.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, 1);
        inside.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -1);
        inside.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, -1);
        inside.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, 1);
        return SelectionPieces.Read(inside, -1).Text == wanted && TrySelectOnce(inside);

        bool TrySelectOnce(TextPatternRange candidate)
        {
            candidate.Select();
            var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(400);
            do
            {
                Thread.Sleep(30); // The browser moves its selection asynchronously.
                var pattern = (TextPattern)element.GetCurrentPattern(TextPattern.Pattern);
                if (pattern.GetSelection() is [{ } selected] && SelectionPieces.Read(selected, -1).Text == wanted)
                {
                    return true;
                }
            } while (DateTime.UtcNow < deadline);

            return false;
        }
    }

    /// <summary>
    /// The part of <paramref name="whole"/> at the given place of its text, or null when it cannot be
    /// found. Counts the text and not the steps, which differ at empty lines and emoji.
    /// </summary>
    public static TextPatternRange? Find(TextPatternRange whole, int start, int length)
    {
        var range = whole.Clone();
        MoveTo(
            () =>
            {
                var before = whole.Clone();
                before.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
                return start - before.GetText(-1).Length;
            },
            steps => range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, steps)
        );
        range.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        MoveTo(
            () => length - range.GetText(-1).Length,
            steps => range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, steps)
        );
        var text = whole.GetText(-1);
        return start + length <= text.Length && range.GetText(-1) == text.Substring(start, length) ? range : null;
    }

    /// <summary>
    /// Moves until nothing is missing. Line breaks and emoji are several characters but one step, so
    /// a move can go too far; when it did not come much closer, the next one is half as long.
    /// </summary>
    private static void MoveTo(Func<int> missing, Action<int> move)
    {
        const int MaximumAttempts = 40;
        var previous = int.MaxValue;
        for (var attempt = 0; attempt < MaximumAttempts && missing() is not 0 and var distance; attempt++)
        {
            var isSlow = Math.Abs(distance) > previous / 2;
            move(isSlow && Math.Abs(distance) > 1 ? distance / 2 : distance);
            previous = Math.Abs(distance);
        }
    }

    /// <summary>Presses the application's own Ctrl+Z until the text is as before.</summary>
    public static void PressUndo(IntPtr window, string before, string after, int steps)
    {
        var text = after;
        try
        {
            ClipboardPaster.WaitForModifierRelease();
            var element = AutomationElement.FocusedElement;
            if (NativeMethods.GetForegroundWindow() != window || ReadAll(element) != after)
            {
                throw new SelectionException(SelectionProblem.CannotUndo);
            }

            for (var step = 0; step < steps && text != before; step++)
            {
                ClipboardPaster.PressUndo(window);
                text = WaitForChange(element, text, settledReads: 1) ?? throw new SelectionException(SelectionProblem.CannotUndo);
            }
        }
        catch (Exception error)
        {
            throw new SelectionException(
                text == after ? SelectionProblem.CannotUndo : SelectionProblem.PartlyUndone,
                error
            );
        }

        if (text != before)
        {
            throw new SelectionException(SelectionProblem.PartlyUndone);
        }
    }
}
