using System.Text;
using System.Windows.Automation.Text;

namespace Automaatkorrektor.App;

/// <summary>A part of the selection and where its text starts in <see cref="SelectionPieces.Text"/>.</summary>
internal sealed record SelectionPiece(TextPatternRange Range, int Offset, int Length);

/// <summary>
/// The text of a selection. Firefox leaves out the line breaks between paragraphs, such as the
/// lines of a Gmail message, so its paragraphs are read one by one and joined with line breaks.
/// The pieces tell where each part of the text is, for replacing words in it later.
/// </summary>
internal sealed class SelectionPieces
{
    private const int MaximumParagraphs = 500;

    /// <summary>Reading must stay well inside the time the reader waits for the text.</summary>
    private static readonly TimeSpan ParagraphTime = TimeSpan.FromMilliseconds(600);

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
        var full = selection.GetText(maximumLength);
        var whole = new SelectionPieces(full, [new SelectionPiece(selection, 0, full.Length)]);
        if (full.IndexOfAny(['\r', '\n']) >= 0 || (maximumLength >= 0 && full.Length >= maximumLength))
        {
            return whole;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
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
            if (clock.Elapsed > ParagraphTime)
            {
                return whole;
            }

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
            if (text.Length > 0)
            {
                text.Append('\n');
            }

            pieces.Add(new SelectionPiece(range, text.Length, piece.Length));
            text.Append(piece);
        }

        return new SelectionPieces(text.ToString(), pieces);
    }
}
