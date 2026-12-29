using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly TemporarySettings _files = new();

    public void Dispose() => _files.Dispose();

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var settings = _files.Open().Current;
        Assert.Equal(AppSettings.Default, settings);
        Assert.False(settings.CopyFromGoogleDocs);
        Assert.False(settings.AllowCorrections);
    }

    [Fact]
    public void Saved_settings_survive_a_restart()
    {
        var saved = new AppSettings(
            null,
            CopyFromGoogleDocs: true,
            AllowCorrections: true,
            PersonalWords: new PersonalDictionary(["Tamm", "ÕS", "e-kiri"]),
            AllowWholeField: true
        );
        _files.Open().Save(saved);
        Assert.Equal(saved, _files.Open().Current);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"AllowCorrections\":\"yes\"}")]
    [InlineData("{\"Shortcut\":\"Ctrl+Alt+E\"}")]
    public void Damaged_values_fall_back_to_defaults(string contents)
    {
        File.WriteAllText(_files.Path, contents);
        Assert.Equal(AppSettings.Default, _files.Open().Current);
    }

    [Fact]
    public void Settings_of_an_older_version_are_kept()
    {
        File.WriteAllText(
            _files.Path,
            "{\"ServiceUrl\":\"https://keel.example.ee\",\"ShowAdvanced\":true,\"ConsentedOrigin\":\"x\",\"AllowCorrections\":true}"
        );
        Assert.Equal(AppSettings.Default with { AllowCorrections = true }, _files.Open().Current);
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
        Assert.ThrowsAny<Exception>(() => store.Save(AppSettings.Default with { AllowCorrections = true }));
        Assert.Equal(AppSettings.Default, store.Current);
    }
}

internal sealed class TemporarySettings : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("automaatkorrektor-").FullName;

    public string Path => System.IO.Path.Combine(_directory, "settings.json");

    public SettingsStore Open() => new(Path);

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
