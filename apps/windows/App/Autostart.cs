using Microsoft.Win32;

namespace Automaatkorrektor.App;

/// <summary>Starts the application when the current user signs in to Windows.</summary>
/// <param name="name">The name of the entry, which Windows also shows in Task Manager.</param>
internal sealed class Autostart(string name)
{
    /// <summary>Tells the application to stay in the tray without opening its flyout.</summary>
    public const string Argument = "--autostart";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Where Windows keeps entries that the user turned off in Task Manager.</summary>
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private static string Command => $"\"{Environment.ProcessPath}\" {Argument}";

    /// <summary>False also when the entry starts a copy in another folder, so that it can be turned on again.</summary>
    public bool IsEnabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);

            // An odd first byte means that the entry is turned off.
            var isTurnedOff = approved?.GetValue(name) is byte[] { Length: > 0 } value && value[0] % 2 == 1;
            return !isTurnedOff
                && string.Equals(run?.GetValue(name) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <exception cref="IOException">Windows did not save the change.</exception>
    /// <exception cref="UnauthorizedAccessException">As above.</exception>
    /// <exception cref="System.Security.SecurityException">As above.</exception>
    public void Set(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            run.SetValue(name, Command);
        }
        else
        {
            run.DeleteValue(name, throwOnMissingValue: false);
        }

        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(name, throwOnMissingValue: false);
    }
}
