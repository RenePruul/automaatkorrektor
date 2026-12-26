using System.Runtime.InteropServices;

namespace Automaatkorrektor.App;

/// <summary>A copy of everything on the clipboard that can be put back later.</summary>
internal sealed class ClipboardSnapshot
{
    private const uint UnicodeText = 13;

    // Formats that hold a drawing handle instead of memory. Windows recreates bitmaps from CF_DIB.
    private static readonly HashSet<uint> HandleFormats = [2, 3, 9, 14, 0x80, 0x82, 0x83, 0x8E];

    // Windows derives one from the other, but its derived copy shifts the image when put back.
    private static readonly uint[] ImageFormats = [8, 17];

    // These refer to the live object of the program that copied, so a copy would be useless.
    private static readonly uint[] LiveFormats =
    [
        NativeMethods.RegisterClipboardFormat("DataObject"),
        NativeMethods.RegisterClipboardFormat("Ole Private Data"),
    ];

    private readonly List<(uint Format, byte[] Data)> _contents = [];

    private ClipboardSnapshot() { }

    private bool HasImage => _contents.Any(content => ImageFormats.Contains(content.Format));

    /// <returns>Null when another program keeps the clipboard busy.</returns>
    public static ClipboardSnapshot? Take(IntPtr owner) =>
        WithClipboard(
            owner,
            () =>
            {
                var snapshot = new ClipboardSnapshot();
                for (uint format = 0; (format = NativeMethods.EnumClipboardFormats(format)) != 0; )
                {
                    if (
                        !HandleFormats.Contains(format)
                        && !LiveFormats.Contains(format)
                        && !(ImageFormats.Contains(format) && snapshot.HasImage)
                        && Read(format) is { } data
                    )
                    {
                        snapshot._contents.Add((format, data));
                    }
                }

                return snapshot;
            }
        );

    public static string? ReadText(IntPtr owner) =>
        WithClipboard(
            owner,
            () =>
            {
                if (Read(UnicodeText) is not { } data)
                {
                    return null;
                }

                var text = MemoryMarshal.Cast<byte, char>(data);
                var end = text.IndexOf('\0');
                return new string(end < 0 ? text : text[..end]);
            }
        );

    /// <summary>
    /// Restores the contents unless the user has copied something since
    /// <paramref name="sequence"/>, and keeps them from entering clipboard history again.
    /// </summary>
    public bool Restore(IntPtr owner, uint sequence) =>
        WithClipboard(
            owner,
            () =>
            {
                if (NativeMethods.GetClipboardSequenceNumber() != sequence)
                {
                    return "kept";
                }

                if (!NativeMethods.EmptyClipboard())
                {
                    return null;
                }

                foreach (var (format, data) in _contents)
                {
                    Write(format, data);
                }

                if (_contents.Count > 0)
                {
                    Write(NativeMethods.RegisterClipboardFormat("CanIncludeInClipboardHistory"), new byte[4]);
                    Write(NativeMethods.RegisterClipboardFormat("CanUploadToCloudClipboard"), new byte[4]);
                }

                return "restored";
            }
        )
            is not null;

    private static T? WithClipboard<T>(IntPtr owner, Func<T?> action)
        where T : class
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (NativeMethods.OpenClipboard(owner))
            {
                try
                {
                    return action();
                }
                finally
                {
                    NativeMethods.CloseClipboard();
                }
            }

            Thread.Sleep(25);
        }

        return null;
    }

    private static byte[]? Read(uint format)
    {
        var handle = NativeMethods.GetClipboardData(format);
        var size = handle == IntPtr.Zero ? 0 : checked((int)NativeMethods.GlobalSize(handle));
        var memory = size == 0 ? IntPtr.Zero : NativeMethods.GlobalLock(handle);
        if (memory == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var data = new byte[size];
            Marshal.Copy(memory, data, 0, size);
            return data;
        }
        finally
        {
            NativeMethods.GlobalUnlock(handle);
        }
    }

    internal static void Write(uint format, byte[] data)
    {
        const uint Moveable = 2;
        var handle = NativeMethods.GlobalAlloc(Moveable, (nuint)data.Length);
        var memory = handle == IntPtr.Zero ? IntPtr.Zero : NativeMethods.GlobalLock(handle);
        if (memory != IntPtr.Zero)
        {
            Marshal.Copy(data, 0, memory, data.Length);
            NativeMethods.GlobalUnlock(handle);
            if (NativeMethods.SetClipboardData(format, handle) != IntPtr.Zero)
            {
                return; // The clipboard owns the memory now.
            }
        }

        NativeMethods.GlobalFree(handle);
    }
}
