namespace Automaatkorrektor.Core;

/// <summary>Replaces <paramref name="Length"/> characters at <paramref name="Start"/> with <paramref name="Text"/>.</summary>
public sealed record TextChange(int Start, int Length, string Text)
{
    public int End => Start + Length;

    /// <summary>
    /// The one change that turns <paramref name="original"/> into <paramref name="changed"/>,
    /// widened to whole words, or null when the texts are the same.
    /// </summary>
    public static TextChange? Between(string original, string changed)
    {
        if (original == changed)
        {
            return null;
        }

        var limit = Math.Min(original.Length, changed.Length);
        var prefix = 0;
        while (prefix < limit && original[prefix] == changed[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (
            suffix < limit - prefix
            && original[original.Length - 1 - suffix] == changed[changed.Length - 1 - suffix]
        )
        {
            suffix++;
        }

        // Widen the change so that it does not cut a word. The widened part is the same in
        // both texts, so the change stays correct.
        while (
            prefix > 0
            && IsWordCharacter(original[prefix - 1])
            && (IsWordAt(original, prefix) || IsWordAt(changed, prefix))
        )
        {
            prefix--;
        }

        while (
            suffix > 0
            && IsWordCharacter(original[^suffix])
            && (IsWordAt(original, original.Length - suffix - 1) || IsWordAt(changed, changed.Length - suffix - 1))
        )
        {
            suffix--;
        }

        // Something only added, such as a comma, takes the word next to it along.
        if (original.Length - suffix == prefix)
        {
            if (prefix > 0 && IsWordCharacter(original[prefix - 1]))
            {
                while (prefix > 0 && IsWordCharacter(original[prefix - 1]))
                {
                    prefix--;
                }
            }
            else
            {
                while (suffix > 0 && IsWordCharacter(original[^suffix]))
                {
                    suffix--;
                }
            }
        }

        return new TextChange(prefix, original.Length - suffix - prefix, changed[prefix..^suffix]);
    }

    /// <returns>The text with all changes made, or null when they overlap.</returns>
    public static string? ApplyAll(string text, IReadOnlyList<TextChange> changes)
    {
        var result = new System.Text.StringBuilder();
        var position = 0;
        foreach (var change in changes.OrderBy(change => change.Start))
        {
            if (change.Start < position || change.End > text.Length)
            {
                return null;
            }

            result.Append(text, position, change.Start - position).Append(change.Text);
            position = change.End;
        }

        return result.Append(text, position, text.Length - position).ToString();
    }

    private static bool IsWordAt(string text, int index) =>
        index >= 0 && index < text.Length && IsWordCharacter(text[index]);

    private static bool IsWordCharacter(char character) => char.IsLetterOrDigit(character) || character == '\u00AD';
}
