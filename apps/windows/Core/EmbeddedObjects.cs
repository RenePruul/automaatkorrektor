using System.Text.RegularExpressions;

namespace Automaatkorrektor.Core;

/// <summary>
/// Images and other objects inside a selection. Browsers show each of them to other programs as
/// the character U+FFFC, which means nothing to the services and is not text of the user.
/// </summary>
public static partial class EmbeddedObjects
{
    public const char Placeholder = '\uFFFC';

    /// <summary>
    /// The text without objects, for the services. All positions stay the same: a space stands for
    /// an object between the words of a line and a line break for any other object.
    /// </summary>
    public static string Hide(string text) =>
        InlinePattern().Replace(text, match => new string(' ', match.Length)).Replace(Placeholder, '\n');

    /// <summary>The text without objects, for the clipboard. Words around an object stay apart.</summary>
    public static string Remove(string text)
    {
        var withoutInline = InlinePattern().Replace(text, "");
        return ObjectsPattern().Replace(
            withoutInline,
            match =>
            {
                var end = match.Index + match.Length;
                var isApart =
                    match.Index == 0
                    || end == withoutInline.Length
                    || char.IsWhiteSpace(withoutInline[match.Index - 1])
                    || char.IsWhiteSpace(withoutInline[end]);
                return isApart ? "" : "\n";
            }
        );
    }

    /// <summary>Chrome adds a line break on both sides of an object, also in the middle of a line.</summary>
    [GeneratedRegex("(?<=[ \u00A0])\n?(?:\uFFFC\n?)+(?=[ \u00A0])")]
    private static partial Regex InlinePattern();

    [GeneratedRegex("\uFFFC+")]
    private static partial Regex ObjectsPattern();
}
