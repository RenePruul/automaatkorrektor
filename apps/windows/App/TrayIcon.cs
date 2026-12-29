using System.Drawing;
using Forms = System.Windows.Forms;

namespace Automaatkorrektor.App;

internal sealed class TrayIcon : IDisposable
{
    private readonly Icon _icon = LoadIcon();
    private readonly Forms.NotifyIcon _notifyIcon;

    public TrayIcon(Action clicked)
    {
        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = "Automaatkorrektor",
            Visible = true,
        };
        _notifyIcon.MouseUp += (_, _) => clicked();
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _icon.Dispose();
    }

    /// <summary>The image that was made for the scale of the taskbar.</summary>
    private static Icon LoadIcon()
    {
        var address = new Uri("Icon/automaatkorrektor.ico", UriKind.Relative);
        using var file = System.Windows.Application.GetResourceStream(address).Stream;
        return new Icon(file, Forms.SystemInformation.SmallIconSize);
    }
}
