using System.Text;
using System.Windows.Automation.Text;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>A part of the selection and where its text starts in <see cref="SelectionPieces.Text"/>.</summary>
internal sealed record SelectionPiece(TextPatternRange Range, int Offset, int Length);

/// <summary>
/// The text of a selection. Firefox leaves out the line breaks between paragraphs, such as the
/// lines of a Gmail message, so its paragraphs are read one by one and joined with line breaks.
/// It does give the line break of an empty line, which is then not added again.
/// The pieces tell where each part of the text is, for replacing words in it later.
/// </summary>
internal sealed class SelectionPieces
{
    /// <summary>
    /// Keeps reading well inside the time the reader waits for the text. A time limit here would
    /// give the same selection a different text each time.
    /// </summary>
    private const int MaximumParagraphs = 500;

    private SelectionPieces(string text, IReadOnlyList<SelectionPiece> pieces)
    {
        Text = text;
        Pieces = pieces;
    }

    public string Text { get; }
    public IReadOnlyList<SelectionPiece> Pieces { get; }

    /// <param name="maximumLength">As for <see cref="TextPatternRange.GetText"/>; -1 for all.</param>
    public static SelectionPieces Read(TextPatternRange selection, int maximumLength)
    {
        selection = WithLostEnd(selection, maximumLength);
        var full = selection.GetText(maximumLength);
        var whole = new SelectionPieces(full, [new SelectionPiece(selection, 0, full.Length)]);
        var mayMissBreaks = full.IndexOfAny(['\r', '\n']) < 0 || IsFirefox(selection);
        if (!mayMissBreaks || (maximumLength >= 0 && full.Length >= maximumLength))
        {
            return whole;
        }

        var ranges = new List<TextPatternRange>();
        var texts = new List<string>();
        var cursor = selection.Clone();
        cursor.MoveEndpointByRange(TextPatternRangeEndpoint.End, cursor, TextPatternRangeEndpoint.Start);
        while (ranges.Count < MaximumParagraphs)
        {
            var piece = cursor.Clone();
            piece.ExpandToEnclosingUnit(TextUnit.Paragraph);
            if (piece.CompareEndpoints(TextPatternRangeEndpoint.Start, selection, TextPatternRangeEndpoint.Start) < 0)
            {
                piece.MoveEndpointByRange(TextPatternRangeEndpoint.Start, selection, TextPatternRangeEndpoint.Start);
            }

            var isLast =
                piece.CompareEndpoints(TextPatternRangeEndpoint.End, selection, TextPatternRangeEndpoint.End) >= 0;
            if (isLast)
            {
                piece.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection, TextPatternRangeEndpoint.End);
            }

            ranges.Add(piece);
            texts.Add(piece.GetText(-1));
            if (
                isLast
                || cursor.Move(TextUnit.Paragraph, 1) == 0
                || cursor.CompareEndpoints(TextPatternRangeEndpoint.Start, selection, TextPatternRangeEndpoint.End) >= 0
            )
            {
                break;
            }
        }

        // Use the pieces only when they are exactly the selected text without its line breaks.
        if (ranges.Count < 2 || string.Concat(texts) != full)
        {
            return whole;
        }

        var text = new StringBuilder();
        var pieces = new List<SelectionPiece>();
        foreach (var (range, piece) in ranges.Zip(texts))
        {
            if (text.Length > 0 && text[^1] != '\n')
            {
                text.Append('\n');
            }

            pieces.Add(new SelectionPiece(range, text.Length, piece.Length));
            text.Append(piece);
        }

        return new SelectionPieces(text.ToString(), pieces);
    }

    private static bool IsFirefox(TextPatternRange range) =>
        range.GetEnclosingElement()?.Current.FrameworkId == UiaFocusedElement.Firefox;

    /// <summary>
    /// Chrome reports the end of a selection one character too early for every image inside its
    /// last paragraph. When no more than that is missing from the paragraph, it is added back.
    /// </summary>
    private static TextPatternRange WithLostEnd(TextPatternRange selection, int maximumLength)
    {
        var text = selection.GetText(maximumLength);
        var images = text.Count(character => character == EmbeddedObjects.Placeholder);

        // Only Chrome puts line breaks around images.
        var isChrome = text.Contains("\n" + EmbeddedObjects.Placeholder) || text.Contains(EmbeddedObjects.Placeholder + "\n");
        if (!isChrome || (maximumLength >= 0 && text.Length >= maximumLength))
        {
            return selection;
        }

        var longer = selection.Clone();
        var moved = longer.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, images + 1);
        var longerText = longer.GetText(-1);
        if (moved <= 0 || !longerText.StartsWith(text, StringComparison.Ordinal))
        {
            return selection;
        }

        var added = longerText[text.Length..];
        var lineEnd = added.IndexOf('\n');
        var lost = lineEnd >= 0 ? lineEnd : added.Length;
        if (lost == 0 || lost > images)
        {
            return selection; // The selection ends in the middle of a paragraph.
        }

        var corrected = selection.Clone();
        corrected.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, lost);
        return corrected.GetText(-1) == text + added[..lost] ? corrected : selection;
    }
}
