using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly TemporarySettings _files = new();

    public void Dispose() => _files.Dispose();

    [Fact]
    public void Missing_file_gives_local_defaults_with_advanced_options_hidden()
    {
        var settings = _files.Open().Current;
        Assert.Equal(AppSettings.Default, settings);
        Assert.True(settings.Endpoint.IsLocal);
        Assert.False(settings.ShowAdvanced);
        Assert.False(settings.CopyFromGoogleDocs);
        Assert.False(settings.AllowCorrections);
    }

    [Fact]
    public void Saved_settings_survive_a_restart()
    {
        var endpoint = ServiceEndpoint.Parse("https://keel.example.ee:8443");
        var saved = new AppSettings(
            endpoint,
            null,
            true,
            endpoint.ConsentOrigin,
            CopyFromGoogleDocs: true,
            AllowCorrections: true,
            PersonalWords: new PersonalDictionary(["Tamm", "ÕS", "e-kiri"])
        );
        _files.Open().Save(saved);
        Assert.Equal(saved, _files.Open().Current);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"ShowAdvanced\":\"yes\"}")]
    [InlineData("{\"ServiceUrl\":\"http://example.com\",\"Shortcut\":\"Ctrl+Alt+E\",\"ConsentedOrigin\":\"x\"}")]
    public void Damaged_values_fall_back_to_defaults(string contents)
    {
        File.WriteAllText(_files.Path, contents);
        Assert.Equal(AppSettings.Default, _files.Open().Current);
    }

    [Fact]
    public void Damaged_dictionary_words_are_left_out()
    {
        File.WriteAllText(_files.Path, "{\"PersonalWords\":[\"Tamm\",null,\"\",\"kaks sõna\",\"123\",\"tamm\"]}");
        Assert.Equal(["Tamm"], _files.Open().Current.Dictionary.Words);

        File.WriteAllText(_files.Path, "{\"PersonalWords\":\"Tamm\"}");
        Assert.Equal(AppSettings.Default, _files.Open().Current);
    }

    [Fact]
    public void Failed_save_keeps_the_previous_settings()
    {
        var store = _files.Open();
        Directory.CreateDirectory(_files.Path);
        Assert.ThrowsAny<Exception>(() => store.Save(AppSettings.Default with { ShowAdvanced = true }));
        Assert.Equal(AppSettings.Default, store.Current);
    }

    [Fact]
    public void Consent_covers_only_the_exact_origin()
    {
        var consented = ServiceEndpoint.Parse("https://keel.example.ee");
        var settings = AppSettings.Default with { ConsentedOrigin = consented.ConsentOrigin };
        Assert.True(settings.MaySendTo(consented));
        Assert.True(settings.MaySendTo(ServiceEndpoint.Default));
        Assert.False(settings.MaySendTo(ServiceEndpoint.Parse("https://keel.example.ee:8443")));
        Assert.False(settings.MaySendTo(ServiceEndpoint.Parse("https://muu.example.ee")));
    }
}

internal sealed class TemporarySettings : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("automaatkorrektor-").FullName;

    public string Path => System.IO.Path.Combine(_directory, "settings.json");

    public SettingsStore Open() => new(Path);

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
