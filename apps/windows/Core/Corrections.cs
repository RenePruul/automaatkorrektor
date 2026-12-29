using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Automaatkorrektor.Core;

public enum SuggestionKind
{
    Spelling,
    Punctuation,
    Grammar,
    Wording,
}

/// <param name="Before">The text to change, with a neighbouring word when something is only added.</param>
/// <param name="After">The same place after the change.</param>
/// <param name="Word">Exactly the original text that changes; empty when something is only added.</param>
public sealed record Suggestion(
    string Before,
    string After,
    string Explanation,
    SuggestionKind Kind = SuggestionKind.Wording,
    string Word = ""
)
{
    /// <summary>Where the change is in the sentence, or null when it covers the whole sentence.</summary>
    public SuggestionContext? Context { get; init; }

    /// <summary>Where the context comes from, to renew it when another suggestion is applied.</summary>
    internal SuggestionPlace? Place { get; init; }

    /// <summary>The same suggestion after <paramref name="change"/> was made elsewhere in the text.</summary>
    internal Suggestion Following(TextChange change) =>
        Place?.After(change) is { } place
            ? this with { Place = place, Context = SuggestionContext.Around(place.Sentence, place.Start, place.End) }
            : this with { Place = null };

    /// <summary>A single word that may be added to the personal dictionary.</summary>
    public bool IsSingleWord =>
        Kind == SuggestionKind.Spelling
        && Word.Length > 0
        && Word.All(c => char.IsLetterOrDigit(c) || c is '-' or '\'' or '’');
}

/// <param name="SentenceStart">Where the sentence starts in the whole text.</param>
/// <param name="Start">Where the marked part starts in the sentence.</param>
/// <param name="End">Where the marked part ends in the sentence.</param>
internal sealed record SuggestionPlace(string Sentence, int SentenceStart, int Start, int End)
{
    /// <returns>Null when the change touches the marked part or the edge of the sentence.</returns>
    public SuggestionPlace? After(TextChange change)
    {
        var (from, to) = (change.Start - SentenceStart, change.End - SentenceStart);
        var growth = change.Text.Length - change.Length;
        if (to <= 0)
        {
            return this with { SentenceStart = SentenceStart + growth };
        }

        if (from >= Sentence.Length)
        {
            return this;
        }

        if (from < 0 || to > Sentence.Length || (from < End && to > Start))
        {
            return null;
        }

        var moved = to <= Start ? growth : 0;
        return new SuggestionPlace(
            Sentence[..from] + change.Text + Sentence[to..],
            SentenceStart,
            Start + moved,
            End + moved
        );
    }
}

/// <summary>The original text around a suggestion, shortened to a few words on both sides.</summary>
public sealed partial record SuggestionContext(string Left, string Marked, string Right)
{
    private const int MaximumSide = 32;
    private static readonly char[] LineBreaks = ['\t', '\r', '\n'];

    public static SuggestionContext? Around(string text, int start, int end)
    {
        var left = text[..start];
        left = left[(left.LastIndexOfAny(LineBreaks) + 1)..].TrimStart();
        if (left.Length > MaximumSide)
        {
            var space = left.IndexOf(' ', left.Length - MaximumSide);
            left = "…" + (space < 0 ? "" : left[(space + 1)..]);
        }

        var right = text[end..];
        right = (right.IndexOfAny(LineBreaks) is >= 0 and var lineEnd ? right[..lineEnd] : right).TrimEnd();
        if (right.Length > MaximumSide)
        {
            var space = right.LastIndexOf(' ', MaximumSide);
            right = (space < 0 ? "" : right[..space]) + "…";
        }

        // Hidden images leave several spaces behind.
        left = RepeatedSpaces().Replace(left, " ");
        right = RepeatedSpaces().Replace(right, " ");
        return left.Length + right.Length == 0 ? null : new SuggestionContext(left, text[start..end], right);
    }

    [GeneratedRegex(" {2,}")]
    private static partial Regex RepeatedSpaces();
}

/// <param name="CorrectedText">
/// The original text with exactly the listed suggestions applied, or null when the answer
/// could not be matched to the original text.
/// </param>
public sealed record CorrectionResult(IReadOnlyList<Suggestion> Suggestions, string? CorrectedText)
{
    /// <summary>The checked text.</summary>
    public string Original { get; init; } = string.Empty;

    /// <summary>Applies only the suggestions with the given numbers.</summary>
    internal Func<IReadOnlyCollection<int>, string?>? Applier { get; init; }

    /// <returns>The original text with only the accepted suggestions, or null when that is unknown.</returns>
    public string? CorrectedWith(IReadOnlyCollection<int> accepted) =>
        accepted.Count == Suggestions.Count && accepted.All(index => index >= 0 && index < Suggestions.Count)
            ? CorrectedText
            : accepted.Count == 0 && CorrectedText is not null ? Original
            : Applier?.Invoke(accepted);

    /// <summary>The same result with only the <paramref name="kept"/> suggestions.</summary>
    public CorrectionResult Only(IReadOnlyList<int> kept) =>
        new([.. kept.Select(index => Suggestions[index])], CorrectedWith(kept))
        {
            Original = Original,
            Applier = accepted => CorrectedWith([.. accepted.Select(index => kept[index])]),
        };

    /// <summary>
    /// The result for the text after one suggestion was put into it, with only the
    /// <paramref name="remaining"/> suggestions left. Null when that text is unknown.
    /// </summary>
    public CorrectionResult? After(int applied, IReadOnlyList<int> remaining)
    {
        if (CorrectedWith([applied]) is not { } text || CorrectedWith([applied, .. remaining]) is not { } corrected)
        {
            return null;
        }

        var change = TextChange.Between(Original, text);
        var suggestions = remaining
            .Select(index => change is null ? Suggestions[index] : Suggestions[index].Following(change))
            .ToList();
        return new CorrectionResult(suggestions, corrected)
        {
            Original = text,
            Applier = accepted => CorrectedWith([applied, .. accepted.Select(index => remaining[index])]),
        };
    }

    /// <summary>
    /// The parts of the original text to replace, one per suggestion when possible so that
    /// the rest of the text, and its formatting, stays untouched.
    /// </summary>
    public IReadOnlyList<TextChange>? ChangesFor(IReadOnlyCollection<int> accepted)
    {
        if (CorrectedWith(accepted) is not { } corrected)
        {
            return null;
        }

        if (Applier is not null)
        {
            var changes = new List<TextChange>();
            foreach (var index in accepted.Order())
            {
                if (Applier([index]) is not { } single)
                {
                    changes = null;
                    break;
                }

                if (TextChange.Between(Original, single) is { } change)
                {
                    changes.Add(change);
                }
            }

            if (changes is not null && TextChange.ApplyAll(Original, changes) == corrected)
            {
                return changes;
            }
        }

        return TextChange.Between(Original, corrected) is { } whole ? [whole] : [];
    }
}

public interface ICorrector
{
    Task<CorrectionResult> CorrectAsync(string text, CancellationToken cancellation);
}

/// <summary>The public Estonian grammar service of the University of Tartu NLP group.</summary>
public sealed partial class TartuNlpCorrector(
    string baseUrl = TartuNlpCorrector.ServiceUrl,
    TimeSpan? timeout = null
) : ICorrector, IDisposable
{
    public const string ServiceUrl = "https://api.tartunlp.ai/grammar";
    public const int MaximumFragments = 100;
    private const int MaximumResponseBytes = 4 * 1024 * 1024;
    private const int ParallelRequests = 4;

    private readonly JsonServiceClient _client = new(timeout ?? TimeSpan.FromSeconds(60), MaximumResponseBytes);

    public async Task<CorrectionResult> CorrectAsync(string text, CancellationToken cancellation)
    {
        // Positions in both texts are the same, so corrections are applied to the original one.
        var sent = EmbeddedObjects.Hide(text);
        var sentences = await RequestAsync(sent, cancellation);
        if (Locate(sent, sentences) is not { } located)
        {
            return new CorrectionResult([.. sentences.SelectMany(sentence => Edits(sentence)).Select(Describe)], null)
            {
                Original = text,
            };
        }

        // The service reads lines without a full stop, such as lists and tables, as one
        // sentence and may merge them. Ask about the parts of such a sentence separately.
        var fragments = located
            .Where(item => item.Sentence.Original.IndexOfAny(Separators) >= 0 && !KeepsLines(item.Sentence))
            .SelectMany(item => FragmentPattern().Matches(sent[item.Start..item.End]).Select(m => (item, m)))
            .ToList();
        if (fragments.Count > MaximumFragments)
        {
            throw new ServiceException(ServiceFailure.TooManyLines);
        }

        using var gate = new SemaphoreSlim(ParallelRequests);
        var answers = await Task.WhenAll(
            fragments.Select(async fragment =>
            {
                await gate.WaitAsync(cancellation);
                try
                {
                    return await RequestAsync(fragment.m.Value, cancellation);
                }
                finally
                {
                    gate.Release();
                }
            })
        );

        var split = fragments.Select(fragment => fragment.item.Start).ToHashSet();
        var edits = located
            .Where(item => !split.Contains(item.Start))
            .SelectMany(item => Edits(item.Sentence).Select(edit => edit.MovedBy(item.Start)))
            .ToList();
        foreach (var ((item, match), answer) in fragments.Zip(answers))
        {
            var start = item.Start + match.Index;
            foreach (var part in Locate(match.Value, answer) ?? [])
            {
                edits.AddRange(
                    Edits(part.Sentence)
                        .Select(edit => edit.MovedBy(start + part.Start).InFragment(start, start + match.Length))
                        .Where(edit => !LooksSame(edit.Before, edit.After))
                );
            }
        }

        // A correction that reaches over an image would remove it.
        var ordered = edits
            .Where(edit => text.AsSpan(edit.Start, edit.End - edit.Start).SequenceEqual(edit.Before))
            .OrderBy(edit => edit.Start)
            .ToList();
        return new CorrectionResult([.. ordered.Select(Describe)], Apply(text, ordered))
        {
            Original = text,
            Applier = accepted => Apply(text, [.. accepted.Order().Select(index => ordered[index])]),
        };
    }

    public void Dispose() => _client.Dispose();

    private async Task<Sentence[]> RequestAsync(string text, CancellationToken cancellation)
    {
        var body = await _client.PostAsync(baseUrl + "/v2", new { language = "et", text }, cancellation);
        try
        {
            var sentences = JsonSerializer.Deserialize<Response>(body)?.Corrections;
            if (
                sentences is not null
                && sentences.All(sentence =>
                    sentence is { Original: not null, Corrected: not null, Changes: not null }
                    && sentence.Changes.All(change =>
                        change is { OriginalText: not null, CorrectedText: not null, Explanation.Short: not null }
                    )
                )
            )
            {
                return sentences;
            }
        }
        catch (JsonException)
        {
            // Reported below.
        }

        throw new ServiceException(ServiceFailure.InvalidResponse);
    }

    /// <summary>Finds every sentence in the text; only spaces may remain between them.</summary>
    private static List<(Sentence Sentence, int Start, int End)>? Locate(string text, Sentence[] sentences)
    {
        var located = new List<(Sentence, int, int)>();
        var position = 0;
        foreach (var sentence in sentences)
        {
            var start = text.IndexOf(sentence.Original, position, StringComparison.Ordinal);
            if (start < 0 || !string.IsNullOrWhiteSpace(text[position..start]))
            {
                return null;
            }

            position = start + sentence.Original.Length;
            located.Add((sentence, start, position));
        }

        return string.IsNullOrWhiteSpace(text[position..]) ? located : null;
    }

    private static bool KeepsLines(Sentence sentence)
    {
        var edits = ListedEdits(sentence);
        return edits is not null
            && edits.All(edit => edit.Before.IndexOfAny(Separators) < 0)
            && Explains(edits, sentence);
    }

    /// <summary>The corrections to show and apply, without those that look identical.</summary>
    private static IEnumerable<Edit> Edits(Sentence sentence)
    {
        var edits = ListedEdits(sentence);
        if (edits is null || (edits.Count > 0 && !Explains(edits, sentence)))
        {
            var (original, corrected) = (sentence.Original, sentence.Corrected);
            edits =
            [
                new Edit(
                    original,
                    corrected,
                    0,
                    original.Length,
                    0,
                    corrected.Length,
                    "Korrektor sõnastas lause ümber.",
                    SuggestionKind.Wording
                ),
            ];
        }

        return edits.Where(edit => !LooksSame(edit.Before, edit.After));
    }

    /// <summary>
    /// Whether the listed changes really produce the corrected sentence. The service also
    /// drops quotation marks without listing that, which is ignored so that they are kept.
    /// </summary>
    private static bool Explains(IReadOnlyList<Edit> edits, Sentence sentence)
    {
        static string Simplify(string value) => IgnoredPattern().Replace(value, "").Normalize();
        return Apply(sentence.Original, edits) is { } applied && Simplify(applied) == Simplify(sentence.Corrected);
    }

    /// <summary>Joins changes of the same place. Null when the positions are wrong.</summary>
    private static List<Edit>? ListedEdits(Sentence sentence)
    {
        var (original, corrected) = (sentence.Original, sentence.Corrected);
        var edits = new List<Edit>();
        foreach (var change in sentence.Changes)
        {
            var start = Utf16Index(original, change.OriginalStart);
            var end = Utf16Index(original, change.OriginalEnd);
            var newStart = Utf16Index(corrected, change.CorrectedStart);
            var newEnd = Utf16Index(corrected, change.CorrectedEnd);
            if (
                start < 0
                || newStart < 0
                || end < start
                || newEnd < newStart
                || original[start..end] != change.OriginalText
                || corrected[newStart..newEnd] != change.CorrectedText
            )
            {
                return null;
            }

            var edit = new Edit(
                original,
                corrected,
                start,
                end,
                newStart,
                newEnd,
                change.Explanation.Short,
                KindOf(change.ErrorType)
            );
            if (edits.LastOrDefault() is { } previous && edit.Continues(previous))
            {
                edits[^1] = previous.JoinedWith(edit);
            }
            else
            {
                edits.Add(edit);
            }
        }

        return edits;
    }

    private static Suggestion Describe(Edit edit)
    {
        var (before, after) = (edit.Before, edit.After);
        var (original, start, end) = (edit.Original, edit.SentenceStart, edit.SentenceEnd);
        var (markedStart, markedEnd) = (start, end);
        if (IsInvisible(before) || IsInvisible(after))
        {
            // An added comma says nothing on its own, so show the word next to it.
            var left = original[..start].TrimEnd();
            if (left.Length > 0)
            {
                var word = left[(left.LastIndexOfAny(Spaces) + 1)..];
                markedStart = left.Length - word.Length;
                markedEnd = before.Length == 0 ? left.Length : end;
                before = before.Length == 0 ? word : word + original[left.Length..end];
                after = after.Length == 0 ? word : word + (edit.HasSpaceBefore ? " " : "") + after;
            }
            else
            {
                var right = original[end..].TrimStart();
                var word = right.IndexOfAny(Spaces) is >= 0 and var space ? right[..space] : right;
                markedStart = before.Length == 0 ? original.Length - right.Length : start;
                markedEnd = original.Length - right.Length + word.Length;
                before = before.Length == 0 ? word : before + original[end..(original.Length - right.Length)] + word;
                after = after.Length == 0 ? word : after + (edit.HasSpaceAfter ? " " : "") + word;
            }
        }

        return new Suggestion(before, after, edit.Explanation, edit.Kind, edit.Before)
        {
            Context = SuggestionContext.Around(original, markedStart, markedEnd),
            Place = new SuggestionPlace(original, edit.Start - start, markedStart, markedEnd),
        };
    }

    /// <summary>Groups the error types of the service; a combined type is named by its first part.</summary>
    private static SuggestionKind KindOf(string? errorType) =>
        errorType?.Split('+')[0] switch
        {
            "spelling" or "capitalization" or "word_boundary" => SuggestionKind.Spelling,
            "missing_punctuation" or "extra_punctuation" or "wrong_punctuation" => SuggestionKind.Punctuation,
            "case_error" or "verb_form" or "word_order" or "missing_word" or "extra_word" => SuggestionKind.Grammar,
            _ => SuggestionKind.Wording,
        };

    private static bool IsInvisible(string value) =>
        value.All(c => char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format);

    private static bool IsSeparating(char character) =>
        char.IsWhiteSpace(character) || character == EmbeddedObjects.Placeholder;

    private static string? Apply(string text, IReadOnlyList<Edit> edits)
    {
        var result = new StringBuilder();
        var position = 0;
        foreach (var edit in edits)
        {
            if (edit.Start < position)
            {
                return null; // Overlapping suggestions cannot all be applied.
            }

            result.Append(text, position, edit.Start - position);
            position = edit.End;
            var isAfterSpace = result.Length == 0 || IsSeparating(result[^1]);
            var isBeforeSpace = position == text.Length || IsSeparating(text[position]);
            if (edit.After.Length == 0)
            {
                // Removing a word must not leave two spaces or a space before a full stop.
                if (result.Length > 0 && result[^1] == ' ' && (isBeforeSpace || char.IsPunctuation(text[position])))
                {
                    result.Length--;
                }

                continue;
            }

            if (edit.Before.Length == 0 && !edit.HasSpaceBefore && result.Length > 0 && result[^1] == ' ')
            {
                result.Length--;
                result.Append(edit.After).Append(' ');
                continue;
            }

            result.Append(edit.HasSpaceBefore && !isAfterSpace ? " " : "").Append(edit.After);
            result.Append(edit.HasSpaceAfter && !isBeforeSpace ? " " : "");
        }

        return result.Append(text, position, text.Length - position).ToString();
    }

    private static bool LooksSame(string first, string second)
    {
        static string Simplify(string value) => SpacePattern().Replace(value, " ").Normalize();
        return first == second || Simplify(first) == Simplify(second);
    }

    /// <summary>The service counts an emoji as one character, .NET as two.</summary>
    private static int Utf16Index(string sentence, int characters)
    {
        var index = 0;
        for (; characters > 0 && index < sentence.Length; characters--)
        {
            index += char.IsSurrogatePair(sentence, index) ? 2 : 1;
        }

        return characters == 0 ? index : -1;
    }

    private static readonly char[] Spaces = [' ', '\t', '\r', '\n', '\u00A0'];
    private static readonly char[] Separators = ['\t', '\r', '\n'];

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacePattern();

    [GeneratedRegex("[\\s„“”\"«»]+")]
    private static partial Regex IgnoredPattern();

    /// <summary>The text of one line or table cell that has letters, without its list marker.</summary>
    [GeneratedRegex(@"(?<=(?:^|[\t\r\n])\s*(?:(?:[-*•–—]|\d+[.)]|\p{L}\))\s+)?)(?![-*•–—]\s|\d+[.)]\s|\p{L}\)\s)[^\s][^\t\r\n]*(?<=\p{L}[^\t\r\n]*)")]
    private static partial Regex FragmentPattern();

    /// <summary>One correction, positioned both in its sentence and in the whole text.</summary>
    private sealed record Edit(
        string Original,
        string Corrected,
        int SentenceStart,
        int SentenceEnd,
        int CorrectedStart,
        int CorrectedEnd,
        string Explanation,
        SuggestionKind Kind,
        int Offset = 0
    )
    {
        public int Start => Offset + SentenceStart;
        public int End => Offset + SentenceEnd;
        public string Before => Original[SentenceStart..SentenceEnd];
        public string After { get; private init; } = Corrected[CorrectedStart..CorrectedEnd];
        public bool HasSpaceBefore => CorrectedStart > 0 && char.IsWhiteSpace(Corrected[CorrectedStart - 1]);
        public bool HasSpaceAfter => CorrectedEnd < Corrected.Length && char.IsWhiteSpace(Corrected[CorrectedEnd]);

        public Edit MovedBy(int distance) => this with { Offset = Offset + distance };

        /// <summary>An addition or removal right next to another change belongs to the same place.</summary>
        public bool Continues(Edit previous)
        {
            // The service sometimes lists positions in the corrected sentence out of order.
            var isInOrder =
                previous.After.Length == 0
                || After.Length == 0
                || (
                    CorrectedStart >= previous.CorrectedEnd
                    && string.IsNullOrWhiteSpace(Corrected[previous.CorrectedEnd..CorrectedStart])
                );
            if (SentenceStart < previous.SentenceEnd || !isInOrder)
            {
                return false;
            }

            var gap = Original[previous.SentenceEnd..SentenceStart];
            return string.IsNullOrWhiteSpace(gap)
                && gap.IndexOfAny(Separators) < 0
                && (
                    Before.Length == 0
                    || After.Length == 0
                    || (previous.SentenceStart == 0 && (previous.Before.Length == 0 || previous.After.Length == 0))
                );
        }

        public Edit JoinedWith(Edit next)
        {
            // A removal has no place of its own in the corrected sentence.
            var (start, end) =
                After.Length == 0 ? (next.CorrectedStart, next.CorrectedEnd)
                : next.After.Length == 0 ? (CorrectedStart, CorrectedEnd)
                : (CorrectedStart, next.CorrectedEnd);
            return this with
            {
                SentenceEnd = next.SentenceEnd,
                CorrectedStart = start,
                CorrectedEnd = end,
                After = Corrected[start..end],
                Kind = Kind == SuggestionKind.Punctuation ? next.Kind : Kind,
                Explanation = string.Join("\n", new[] { Explanation, next.Explanation }.Where(text => text.Length > 0)),
            };
        }

        /// <summary>List items and table cells need neither a capital letter nor a full stop.</summary>
        public Edit InFragment(int fragmentStart, int fragmentEnd)
        {
            var after = After;
            if (End == fragmentEnd && !Before.EndsWith('.') && after.EndsWith('.'))
            {
                after = after[..^1];
            }

            if (
                Start == fragmentStart
                && Before.Length > 0
                && after.Length > 0
                && char.IsLower(Before[0])
                && after[0] == char.ToUpperInvariant(Before[0])
            )
            {
                after = Before[0] + after[1..];
            }

            return this with { After = after };
        }
    }

    private sealed class Response
    {
        [JsonPropertyName("corrections"), JsonRequired]
        public Sentence[] Corrections { get; set; } = [];
    }

    private sealed class Sentence
    {
        [JsonPropertyName("original"), JsonRequired]
        public string Original { get; set; } = string.Empty;

        [JsonPropertyName("corrected"), JsonRequired]
        public string Corrected { get; set; } = string.Empty;

        [JsonPropertyName("changes"), JsonRequired]
        public Change[] Changes { get; set; } = [];
    }

    private sealed class Change
    {
        [JsonPropertyName("original_text"), JsonRequired]
        public string OriginalText { get; set; } = string.Empty;

        [JsonPropertyName("corrected_text"), JsonRequired]
        public string CorrectedText { get; set; } = string.Empty;

        [JsonPropertyName("char_start_original"), JsonRequired]
        public int OriginalStart { get; set; }

        [JsonPropertyName("char_end_original"), JsonRequired]
        public int OriginalEnd { get; set; }

        [JsonPropertyName("char_start_corrected"), JsonRequired]
        public int CorrectedStart { get; set; }

        [JsonPropertyName("char_end_corrected"), JsonRequired]
        public int CorrectedEnd { get; set; }

        [JsonPropertyName("explanation")]
        public Explanation Explanation { get; set; } = new();

        [JsonPropertyName("error_type")]
        public string? ErrorType { get; set; }
    }

    private sealed class Explanation
    {
        [JsonPropertyName("short")]
        public string Short { get; set; } = string.Empty;
    }
}
