using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public sealed class TextChangeTests
{
    [Theory]
    [InlineData("Ma arvann et", "Ma arvan, et", 3, 6, "arvan,")]
    [InlineData("tere maailm", "tere maailm!", 5, 6, "maailm!")]
    [InlineData("a b", "a, b", 0, 1, "a,")]
    [InlineData("kass koer", "koer", 0, 9, "koer")]
    [InlineData("väga hea hea", "väga hea", 8, 4, "")]
    [InlineData("ilm tuleb ilusk", "tuleb ilus ilm", 0, 15, "tuleb ilus ilm")]
    public void A_change_covers_whole_words(string original, string changed, int start, int length, string text)
    {
        Assert.Equal(new TextChange(start, length, text), TextChange.Between(original, changed));
        Assert.Equal(changed, TextChange.ApplyAll(original, [TextChange.Between(original, changed)!]));
    }

    [Fact]
    public void The_same_text_needs_no_change() => Assert.Null(TextChange.Between("Tere", "Tere"));

    [Fact]
    public void Overlapping_changes_are_refused()
    {
        Assert.Null(TextChange.ApplyAll("abcdef", [new TextChange(0, 3, "x"), new TextChange(2, 2, "y")]));
        Assert.Null(TextChange.ApplyAll("abc", [new TextChange(2, 5, "x")]));
        Assert.Equal("xcy", TextChange.ApplyAll("abcdef", [new TextChange(3, 3, "y"), new TextChange(0, 2, "x")]));
    }
}
