using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public class SupportedApplicationsTests
{
    private static readonly SupportedApplications Applications = new(
        @"C:\Windows",
        @"C:\Program Files",
        @"C:\Program Files (x86)",
        @"C:\Users\x\AppData\Local"
    );

    [Theory]
    [InlineData(@"C:\Windows\System32\notepad.exe")]
    [InlineData(@"c:\windows\NOTEPAD.EXE")]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.WindowsNotepad_11.2_x64__8wekyb3d8bbwe\Notepad\Notepad.exe")]
    public void Windows_notepad_is_supported(string path)
    {
        Assert.True(Applications.IsSupported(path));
        Assert.False(Applications.IsBrowser(path));
    }

    [Theory]
    [InlineData(@"C:\Program Files\Mozilla Firefox\firefox.exe")]
    [InlineData(@"C:\Program Files (x86)\Mozilla Firefox\firefox.exe")]
    [InlineData(@"C:\Users\x\AppData\Local\Mozilla Firefox\firefox.exe")]
    [InlineData(@"C:\Program Files\WindowsApps\Mozilla.Firefox_162.0_x64__n80bbvh6b1yt2\VFS\ProgramFiles\Firefox Package Root\firefox.exe")]
    public void Firefox_is_supported(string path)
    {
        Assert.True(Applications.IsSupported(path));
        Assert.True(Applications.IsFirefox(path));
        Assert.True(Applications.IsBrowser(path));
    }

    [Theory]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe")]
    [InlineData(@"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe")]
    [InlineData(@"C:\Users\x\AppData\Local\Google\Chrome\Application\chrome.exe")]
    public void Chrome_is_supported(string path)
    {
        Assert.True(Applications.IsSupported(path));
        Assert.True(Applications.IsBrowser(path));
        Assert.False(Applications.IsFirefox(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("firefox.exe")]
    [InlineData(@"C:\Users\x\notepad.exe")]
    [InlineData(@"C:\Users\x\Downloads\firefox.exe")]
    [InlineData(@"C:\Program Files\Mozilla Firefox\updater.exe")]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.WindowsNotepad_1\..\Evil\Notepad.exe")]
    [InlineData(@"C:\Program Files\Notepad++\notepad++.exe")]
    [InlineData(@"C:\Users\x\Downloads\chrome.exe")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe")]
    public void Other_programs_are_not_supported(string? path) => Assert.False(Applications.IsSupported(path));
}
