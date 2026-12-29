using System.Text.Json;

namespace Automaatkorrektor.Core;

/// <param name="Shortcut">Null when the user removed the shortcut.</param>
/// <param name="CopyFromGoogleDocs">Whether Google Docs text may be read through the clipboard.</param>
/// <param name="AllowCorrections">Whether text may be sent to TartuNLP for corrections.</param>
/// <param name="AllowWholeField">The same for all text of a field, when nothing is selected in it.</param>
/// <param name="PersonalWords">Words that are never shown as spelling mistakes.</param>
public sealed record AppSettings(
    Shortcut? Shortcut,
    bool CopyFromGoogleDocs = false,
    bool AllowCorrections = false,
    PersonalDictionary? PersonalWords = null,
    bool AllowWholeField = false
)
{
    public PersonalDictionary Dictionary => PersonalWords ?? PersonalDictionary.Empty;

    public static readonly AppSettings Default = new(Shortcut.Default);
}

/// <summary>Keeps settings in one JSON file. Damaged values fall back to safe defaults.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions FileOptions = new() { WriteIndented = true };
    private readonly string _path;

    public SettingsStore(string path)
    {
        _path = path;
        Current = Load(path);
    }

    public AppSettings Current { get; private set; }

    /// <exception cref="IOException">The file could not be written; settings stay unchanged.</exception>
    /// <exception cref="UnauthorizedAccessException">As above.</exception>
    public void Save(AppSettings settings)
    {
        var contents = new FileContents
        {
            Shortcut = settings.Shortcut?.ToString() ?? string.Empty,
            CopyFromGoogleDocs = settings.CopyFromGoogleDocs,
            AllowCorrections = settings.AllowCorrections,
            AllowWholeField = settings.AllowWholeField,
            PersonalWords = [.. settings.Dictionary.Words],
        };

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var temporaryPath = _path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(contents, FileOptions));
        File.Move(temporaryPath, _path, overwrite: true);
        Current = settings;
    }

    private static AppSettings Load(string path)
    {
        FileContents? contents;
        try
        {
            contents = JsonSerializer.Deserialize<FileContents>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return AppSettings.Default;
        }

        if (contents is null)
        {
            return AppSettings.Default;
        }

        var shortcut = Shortcut.Default;
        if (contents.Shortcut == string.Empty)
        {
            shortcut = null;
        }
        else if (Shortcut.TryParse(contents.Shortcut, out var stored))
        {
            shortcut = stored;
        }

        return new AppSettings(
            shortcut,
            contents.CopyFromGoogleDocs,
            contents.AllowCorrections,
            contents.PersonalWords is { } words && new PersonalDictionary(words.OfType<string>()) is { Words.Count: > 0 } dictionary
                ? dictionary
                : null,
            contents.AllowWholeField
        );
    }

    private sealed class FileContents
    {
        public string? Shortcut { get; set; }
        public bool CopyFromGoogleDocs { get; set; }
        public bool AllowCorrections { get; set; }
        public bool AllowWholeField { get; set; }
        public string?[]? PersonalWords { get; set; }
    }
}
