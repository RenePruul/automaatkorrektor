using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public class PasteCheckTests
{
    private const string Before = "Tere!\nMa arvann et \"see\" on hea.\nJuhan";
    private const string After = "Tere!\nMa arvan, et \"see\" on hea.\nJuhan";

    [Theory]
    [InlineData(After, true)]
    [InlineData("Tere!Ma arvan,\u00A0et \"see\" on hea.Juhan", true)]
    [InlineData("Tere!\nMa arvan, et “see” on hea.\nJuhan", true)] // The page changed the quotation marks,
    [InlineData("Tere! \U0001F600\nMa arvan, et \"see\" on hea.\nJuhan Tamm", true)] // or other text.
    [InlineData(Before, false)]
    [InlineData("Tere!\narvan,\narvann et \"see\" on hea.\nJuhan", false)] // Chrome next to a mention.
    [InlineData("Tere!\nMa  et \"see\" on hea.\nJuhan", false)]
    [InlineData("", false)]
    public void Only_the_changed_part_and_its_surroundings_count(string actual, bool isMade) =>
        Assert.Equal(isMade, PasteCheck.IsMade(Before, After, actual));

    [Fact]
    public void The_same_sentence_elsewhere_does_not_hide_a_failure()
    {
        const string Right = "\nEile ütlesin talle, et ma arvan, et see on siiski väga hea mõte.";
        const string Wrong = "\nEile ütlesin talle, et ma arvann et see on siiski väga hea mõte.";
        Assert.False(PasteCheck.IsMade(Right + Wrong, Right + Right, Right + Wrong));
        Assert.True(PasteCheck.IsMade(Right + Wrong, Right + Right, Right + Right));
    }
}
