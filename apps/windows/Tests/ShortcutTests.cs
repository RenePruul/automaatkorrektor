using Automaatkorrektor.Core;

namespace Automaatkorrektor.Tests;

public class ShortcutTests
{
    [Theory]
    [InlineData("Ctrl+Shift+F9", 0x78)]
    [InlineData("Ctrl+Alt+F1", 0x70)]
    [InlineData("Ctrl+Shift+E", 0x45)]
    [InlineData("Alt+Shift+5", 0x35)]
    public void Supported_shortcuts_round_trip(string value, int virtualKey)
    {
        var shortcut = Shortcut.Parse(value);
        Assert.Equal(virtualKey, shortcut.VirtualKey);
        Assert.Equal(value, shortcut.ToString());
    }

    [Theory]
    [InlineData("Ctrl+Alt+E")] // AltGr+E types € on the Estonian layout.
    [InlineData("Ctrl+Alt+Shift+E")]
    [InlineData("Ctrl+C")]
    [InlineData("Alt+F4")]
    [InlineData("Ctrl+F12")]
    [InlineData("Shift+F9")]
    [InlineData("F9")]
    [InlineData("E")]
    [InlineData("Win+Shift+E")]
    [InlineData("Ctrl+Shift+")]
    [InlineData("")]
    [InlineData(null)]
    public void Shortcuts_that_break_typing_or_windows_are_rejected(string? value) =>
        Assert.False(Shortcut.TryParse(value, out _));
}
