using System.Windows.Automation;
using System.Windows.Automation.Text;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>
/// Puts corrections into the selected text after reading it again. Plain text editors get the
/// whole selection in one step, so that one undo restores it. Browsers get each changed word
/// separately, so that the formatting of the rest stays. Google Docs gets the whole selection.
/// </summary>
internal sealed class SelectionReplacer(
    ISelectionReader reader,
    ClipboardPaster paster,
    Func<CancellationToken, Task<bool>> isGoogleDocsFocused
) : ITextReplacer
{
    private static readonly TimeSpan EditorTimeout = TimeSpan.FromSeconds(2);

    public async Task ReplaceAsync(string expectedText, IReadOnlyList<TextChange> changes, CancellationToken cancellation)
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
        await Task.Run(
            () =>
            {
                if (isGoogleDocs)
                {
                    paster.Paste(window, [new PasteStep(null, corrected)]);
                }
                else
                {
                    ReplaceInField(window, expectedText, changes, corrected);
                }
            },
            CancellationToken.None
        );
    }

    private void ReplaceInField(IntPtr window, string expectedText, IReadOnlyList<TextChange> changes, string corrected)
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

        if (TryReplaceInEditor(element, corrected))
        {
            return;
        }

        var read = SelectionPieces.Read(selection, -1);
        if (read.Text != expectedText)
        {
            throw new SelectionException(SelectionProblem.TextChanged);
        }

        var ranges = Locate(read.Pieces, expectedText, changes);
        var steps = ranges is null
            ? [new PasteStep(null, corrected)]
            : changes
                .Zip(ranges)
                .OrderByDescending(pair => pair.First.Start) // Later changes first keep earlier positions valid.
                .Select(pair => new PasteStep(() => SelectExactly(pair.Second, expectedText, pair.First), pair.First.Text))
                .ToList();
        paster.Paste(window, steps);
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
