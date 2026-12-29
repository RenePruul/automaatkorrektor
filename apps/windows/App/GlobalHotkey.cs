using System.Windows.Interop;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>Owns the system-wide shortcut and, while a result is shown, the Esc key.</summary>
internal sealed class GlobalHotkey : IDisposable
{
    private const int Id = 1;
    private const int EscapeId = 2;
    private const uint EscapeKey = 0x1B;
    private static readonly IntPtr MessageOnlyParent = new(-3);
    private readonly HwndSource _source;

    public GlobalHotkey()
    {
        _source = new HwndSource(
            new HwndSourceParameters("AutomaatkorrektorHotkey")
            {
                ParentWindow = MessageOnlyParent,
                WindowStyle = 0, // The default style is visible and would take focus at startup.
            }
        );
        _source.AddHook(OnMessage);
    }

    public event Action? Pressed;
    public event Action? EscapePressed;

    public Shortcut? Shortcut { get; private set; }

    public bool IsActive { get; private set; }

    /// <summary>Whether Esc comes to this application. Other programs do not get it meanwhile.</summary>
    public bool IsEscapeActive { get; private set; }

    public void SetEscape(bool active)
    {
        if (active && !IsEscapeActive)
        {
            IsEscapeActive = NativeMethods.RegisterHotKey(_source.Handle, EscapeId, NativeMethods.ModNoRepeat, EscapeKey);
        }
        else if (!active && IsEscapeActive)
        {
            NativeMethods.UnregisterHotKey(_source.Handle, EscapeId);
            IsEscapeActive = false;
        }
    }

    /// <summary>Replaces the shortcut. When Windows refuses it, the previous one stays in use.</summary>
    public bool TrySet(Shortcut? shortcut)
    {
        var previous = Shortcut;
        Suspend();
        Shortcut = shortcut;
        Resume();
        if (shortcut is null || IsActive)
        {
            return true;
        }

        Shortcut = previous;
        Resume();
        return false;
    }

    public void Suspend()
    {
        if (IsActive)
        {
            NativeMethods.UnregisterHotKey(_source.Handle, Id);
            IsActive = false;
        }
    }

    public void Resume()
    {
        if (!IsActive && Shortcut is { } shortcut)
        {
            // ShortcutModifiers uses the same bit values as MOD_ALT, MOD_CONTROL and MOD_SHIFT.
            IsActive = NativeMethods.RegisterHotKey(
                _source.Handle,
                Id,
                (uint)shortcut.Modifiers | NativeMethods.ModNoRepeat,
                (uint)shortcut.VirtualKey
            );
        }
    }

    public void Dispose()
    {
        Suspend();
        SetEscape(false);
        _source.Dispose();
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == NativeMethods.WmHotkey && wParam == Id)
        {
            handled = true;
            Pressed?.Invoke();
        }
        else if (message == NativeMethods.WmHotkey && wParam == EscapeId)
        {
            handled = true;
            EscapePressed?.Invoke();
        }

        return IntPtr.Zero;
    }
}
