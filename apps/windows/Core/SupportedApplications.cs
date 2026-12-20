namespace Automaatkorrektor.Core;

/// <summary>
/// Recognises applications by full path, so another program cannot pass by copying a file name.
/// </summary>
public sealed class SupportedApplications(
    string windowsDirectory,
    string programFiles,
    string programFilesX86,
    string localApplicationData
)
{
    public bool IsSupported(string? path) => IsNotepad(path) || IsBrowser(path);

    public bool IsBrowser(string? path) => IsFirefox(path) || IsChrome(path);

    public bool IsNotepad(string? path) =>
        IsOneOf(
            path,
            Path.Combine(windowsDirectory, "notepad.exe"),
            Path.Combine(windowsDirectory, "System32", "notepad.exe"),
            Path.Combine(windowsDirectory, "SysWOW64", "notepad.exe")
        ) || IsStorePackage(path, "Microsoft.WindowsNotepad_", "Notepad.exe");

    public bool IsFirefox(string? path) =>
        IsOneOf(
            path,
            Path.Combine(programFiles, "Mozilla Firefox", "firefox.exe"),
            Path.Combine(programFilesX86, "Mozilla Firefox", "firefox.exe"),
            Path.Combine(localApplicationData, "Mozilla Firefox", "firefox.exe")
        ) || IsStorePackage(path, "Mozilla.Firefox_", "firefox.exe");

    public bool IsChrome(string? path) =>
        IsOneOf(
            path,
            Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(programFilesX86, "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(localApplicationData, "Google", "Chrome", "Application", "chrome.exe")
        );

    private static bool IsOneOf(string? path, params string[] expected) =>
        expected.Contains(path, StringComparer.OrdinalIgnoreCase);

    private bool IsStorePackage(string? path, string package, string executable) =>
        path is not null
        && path.StartsWith(Path.Combine(programFiles, "WindowsApps", package), StringComparison.OrdinalIgnoreCase)
        && path.EndsWith('\\' + executable, StringComparison.OrdinalIgnoreCase)
        && !path.Contains("..", StringComparison.Ordinal);
}
