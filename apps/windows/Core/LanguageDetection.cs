using System.Text;

namespace Automaatkorrektor.Core;

public enum LanguageVerdict
{
    Estonian,
    NotEstonian,
    Uncertain,
}

public interface ILanguageDetector
{
    Task<LanguageVerdict> DetectAsync(string text, CancellationToken cancellation);
}

/// <summary>
/// Tells whether text is Estonian without sending it anywhere. Gives the same verdicts as
/// https://github.com/RenePruul/eesti-keele-tuvastaja 0.3.1.
/// </summary>
public sealed class LanguageDetector : ILanguageDetector
{
    private const double MinimumProbability = 0.20;

    /// <summary>Common words that settle short texts, which have too little for the model.</summary>
    private static readonly HashSet<string> EstonianWords =
    [
        "aitäh",
        "armastan",
        "eestikeelne",
        "eestikeelse",
        "eestikeelset",
        "hüvasti",
        "kuidas",
        "küsimus",
        "läheb",
        "palun",
        "sõna",
        "sõnad",
        "sõnu",
        "tere",
        "vabandust",
        "vastus",
        "õhtu",
    ];

    /// <summary>Loaded at the first use, because it takes about 40 MB of memory.</summary>
    private static readonly Lazy<LanguageModel> Model = new(LanguageModel.Load);

    public Task<LanguageVerdict> DetectAsync(string text, CancellationToken cancellation) =>
        Task.Run(() => Detect(text), cancellation);

    public static LanguageVerdict Detect(string text)
    {
        var clean = Clean(text);
        var words = Words(clean);
        if (words.Count == 0)
        {
            return LanguageVerdict.Uncertain;
        }

        if (words.Any(EstonianWords.Contains))
        {
            return LanguageVerdict.Estonian;
        }

        var (language, probability) = Model.Value.Classify(Encoding.UTF8.GetBytes(IsUpper(clean) ? clean.ToLowerInvariant() : clean));
        return probability < MinimumProbability ? LanguageVerdict.Uncertain
            : language == "et" ? LanguageVerdict.Estonian
            : LanguageVerdict.NotEstonian;
    }

    /// <summary>Composes letters with their marks and leaves one space between words.</summary>
    private static string Clean(string text)
    {
        // Half of a surrogate pair, such as at the edge of a selection, and U+FFFE cannot be normalized.
        var valid = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            valid.Append(rune.Value == 0xFFFE ? "\uFFFD" : rune.ToString());
        }

        var words = valid.ToString().Normalize().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words);
    }

    private static List<string> Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var rune in text.ToLowerInvariant().EnumerateRunes())
        {
            if (Rune.IsLetter(rune))
            {
                word.Append(rune.ToString());
            }
            else if (word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
        }

        if (word.Length > 0)
        {
            words.Add(word.ToString());
        }

        return words;
    }

    private static bool IsUpper(string text) =>
        text.EnumerateRunes().Any(Rune.IsUpper) && !text.EnumerateRunes().Any(Rune.IsLower);
}
