using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public class LanguageDetectorTests
{
    [Theory]
    [InlineData("Tere maailm")]
    [InlineData("See on väga hea")]
    [InlineData("paar sõna")]
    [InlineData("See on üks pikem eestikeelne lause.")]
    [InlineData("Homme lähme perega metsa seeni korjama.")]
    [InlineData("HOMME LÄHME PEREGA METSA SEENI KORJAMA.")]
    [InlineData("Ma arvann et se on väga hea.")]
    [InlineData("Homme lähme\r\n\r\nperega metsa\tseeni korjama. \ud83d")]
    [InlineData("Homme lähme perega metsa \ufffe seeni korjama.")]
    public void Estonian(string text) => Assert.Equal(LanguageVerdict.Estonian, LanguageDetector.Detect(text));

    [Theory]
    [InlineData("This is very good")]
    [InlineData("Mitä kuuluu?")]
    [InlineData("Huomenna menemme perheen kanssa metsään.")]
    [InlineData("Det här är svenska")]
    [InlineData("Завтра мы с семьёй пойдём в лес.")]
    [InlineData("Rīt mēs ar ģimeni iesim uz mežu.")]
    public void Other_languages(string text) =>
        Assert.Equal(LanguageVerdict.NotEstonian, LanguageDetector.Detect(text));

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n")]
    [InlineData("12345")]
    [InlineData("👋")]
    [InlineData("\ud83d")]
    [InlineData("OK")]
    [InlineData("internet")]
    public void Too_little_to_tell(string text) =>
        Assert.Equal(LanguageVerdict.Uncertain, LanguageDetector.Detect(text));

    [Fact]
    public void Separate_marks_are_composed() =>
        Assert.Equal(LanguageVerdict.Estonian, LanguageDetector.Detect("O\u0303htu"));

    [Fact]
    public async Task Cancelled_detection_gives_no_verdict() =>
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new LanguageDetector().DetectAsync("Tere", new CancellationToken(canceled: true))
        );
}
