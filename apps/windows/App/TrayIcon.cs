using System.Drawing;
using System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace Automaatkorrektor.App;

internal sealed class TrayIcon : IDisposable
{
    private readonly Icon _icon = DrawIcon(Forms.SystemInformation.SmallIconSize.Width);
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
        NativeMethods.DestroyIcon(_icon.Handle);
        _icon.Dispose();
    }

    private static Icon DrawIcon(int size)
    {
        using var bitmap = new Bitmap(size, size);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var background = new SolidBrush(Color.FromArgb(0x12, 0x86, 0xF3));
        using var shape = new GraphicsPath();
        var corner = size * 0.45f;
        var far = size - 1f - corner;
        shape.AddArc(0, 0, corner, corner, 180, 90);
        shape.AddArc(far, 0, corner, corner, 270, 90);
        shape.AddArc(far, far, corner, corner, 0, 90);
        shape.AddArc(0, far, corner, corner, 90, 90);
        shape.CloseFigure();
        graphics.FillPath(background, shape);
        using var font = new Font("Segoe UI", size * 0.7f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var centered = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        };
        graphics.DrawString("A", font, Brushes.White, new RectangleF(0, 0, size, size), centered);
        return Icon.FromHandle(bitmap.GetHicon());
    }
}
