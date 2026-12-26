namespace Automaatkorrektor.Core;

/// <summary>Words the user has marked as correct. They stay on this computer.</summary>
public sealed class PersonalDictionary : IEquatable<PersonalDictionary>
{
    public const int MaximumWords = 2000;
    public const int MaximumWordLength = 60;
    public static readonly PersonalDictionary Empty = new([]);

    private static readonly StringComparer Comparer = StringComparer.CurrentCultureIgnoreCase;
    private readonly SortedSet<string> _words;

    public PersonalDictionary(IEnumerable<string> words)
    {
        _words = new SortedSet<string>(
            words.Select(word => word.Trim()).Where(IsValid).Take(MaximumWords),
            Comparer
        );
    }

    public IReadOnlyCollection<string> Words => _words;

    public bool Contains(string word) => _words.Contains(word.Trim());

    public PersonalDictionary With(string word) => new(_words.Append(word));

    public PersonalDictionary Without(string word) => new(_words.Where(item => Comparer.Compare(item, word) != 0));

    /// <summary>Makes the changes from <paramref name="before"/> to <paramref name="after"/> in this dictionary.</summary>
    public PersonalDictionary WithChanges(PersonalDictionary before, PersonalDictionary after)
    {
        var removed = before._words.Where(word => !after.Contains(word)).ToHashSet(Comparer);
        var added = after._words.Where(word => !before.Contains(word));
        return new(_words.Where(word => !removed.Contains(word)).Concat(added));
    }

    public static bool IsValid(string word) =>
        word.Length is > 0 and <= MaximumWordLength && !word.Any(char.IsWhiteSpace) && word.Any(char.IsLetter);

    public bool Equals(PersonalDictionary? other) =>
        other is not null && _words.SetEquals(other._words) && _words.Count == other._words.Count;

    public override bool Equals(object? obj) => Equals(obj as PersonalDictionary);

    public override int GetHashCode() => _words.Count;
}
