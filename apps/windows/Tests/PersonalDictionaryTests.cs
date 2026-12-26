using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public sealed class PersonalDictionaryTests
{
    [Fact]
    public void Changes_made_elsewhere_are_kept()
    {
        var opened = new PersonalDictionary(["Tamm", "arvann"]);
        var edited = opened.Without("arvann").With("Kõrvemaa");
        var meanwhile = opened.With("Mari");

        var saved = meanwhile.WithChanges(opened, edited);

        Assert.Equal(["Kõrvemaa", "Mari", "Tamm"], saved.Words);
    }

    [Fact]
    public void Words_are_compared_without_case()
    {
        var dictionary = new PersonalDictionary(["Tamm"]);
        Assert.True(dictionary.Contains("tamm"));
        Assert.Equal(["Tamm"], dictionary.With("TAMM").Words);
        Assert.Empty(dictionary.Without("tamm").Words);
    }

    [Theory]
    [InlineData("")]
    [InlineData("kaks sõna")]
    [InlineData("1990")]
    public void Invalid_words_are_not_added(string word) =>
        Assert.Empty(PersonalDictionary.Empty.With(word).Words);
}
