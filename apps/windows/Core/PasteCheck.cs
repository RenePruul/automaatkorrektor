using System.Globalization;

namespace Automaatkorrektor.Core;

/// <summary>
/// Tells whether a page made a change as it should. Only the changed part and the text next to it
/// count, because pages also change other things, such as quotation marks or suggested endings.
/// </summary>
public static class PasteCheck
{
    private const int ContextLength = 20;

    /// <param name="before">What the field should have held before the change.</param>
    /// <param name="after">What it should hold after the change.</param>
    /// <param name="actual">What it holds.</param>
    public static bool IsMade(string before, string after, string actual)
    {
        var (from, to) = (Words(before), Words(after));
        var limit = Math.Min(from.Length, to.Length);
        var prefix = from.AsSpan().CommonPrefixLength(to);
        var suffix = 0;
        while (suffix < limit - prefix && from[^(suffix + 1)] == to[^(suffix + 1)])
        {
            suffix++;
        }

        var start = Math.Max(0, prefix - ContextLength);
        var end = Math.Min(to.Length, to.Length - suffix + ContextLength);
        var part = to[start..end];
        return part.Length == 0 || Count(Words(actual), part) >= Count(to, part);
    }

    /// <summary>
    /// The text without spaces, line breaks, emoji and images, and with one kind of quotation marks
    /// and dashes: what stays the same when a browser or a page tidies the text.
    /// </summary>
    public static string Words(string text) =>
        string.Concat(
            text.Where(character =>
                    !char.IsWhiteSpace(character)
                    && char.GetUnicodeCategory(character)
                        is not (
                            UnicodeCategory.OtherSymbol
                            or UnicodeCategory.Surrogate
                            or UnicodeCategory.Format
                            or UnicodeCategory.NonSpacingMark
                        )
                )
                .Select(character =>
                    character switch
                    {
                        '“' or '”' or '„' or '«' or '»' => '"',
                        '‘' or '’' or '‚' => '\'',
                        '–' or '—' => '-',
                        _ => character,
                    }
                )
        );

    private static int Count(string text, string part)
    {
        var count = 0;
        for (
            var index = text.IndexOf(part, StringComparison.Ordinal);
            index >= 0;
            index = text.IndexOf(part, index + 1, StringComparison.Ordinal)
        )
        {
            count++;
        }

        return count;
    }
}
