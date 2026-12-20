using System.Text;

namespace Automaatkorrektor.App;

/// <summary>
/// Remembers the window the user worked in, because clicking the tray moves focus to the taskbar.
/// </summary>
internal sealed class ForegroundTracker : IDisposable
{
    private static readonly HashSet<string> TrayClasses =
    [
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
    ];

    private readonly NativeMethods.WinEventHandler _handler; // Keeps the callback alive.
    private readonly IntPtr _hook;
    private IntPtr _target;
    private IntPtr _restoring;

    public ForegroundTracker()
    {
        _handler = OnForegroundChanged;
        _hook = NativeMethods.SetWinEventHook(
            NativeMethods.EventSystemForeground,
            NativeMethods.EventSystemForeground,
            IntPtr.Zero,
            _handler,
            0,
            0,
            NativeMethods.SkipOwnProcess // Assistive tools can briefly activate our own flyout.
        );
        var current = NativeMethods.GetForegroundWindow();
        _target = IsTray(current) ? IntPtr.Zero : current;
    }

    /// <summary>The user switched to another window; focus returned by us does not count.</summary>
    public event Action? UserSwitchedWindow;

    /// <summary>Any other application's window became active.</summary>
    public event Action<IntPtr>? WindowActivated;

    public async Task RestoreTargetAsync()
    {
        if (_target == IntPtr.Zero || NativeMethods.GetForegroundWindow() == _target)
        {
            return;
        }

        var target = _restoring = _target;
        NativeMethods.SetForegroundWindow(target);
        for (var attempt = 0; attempt < 20 && NativeMethods.GetForegroundWindow() != target; attempt++)
        {
            await Task.Delay(25);
        }

        await Task.Delay(50); // The window moves keyboard focus to its text field after activation.
        _restoring = IntPtr.Zero;
    }

    /// <summary>
    /// Moves focus to <paramref name="helper"/> and straight back, so that the target
    /// application announces its focused field again.
    /// </summary>
    public async Task RefocusAsync(IntPtr target, IntPtr helper)
    {
        _restoring = target;
        NativeMethods.SetForegroundWindow(helper);
        for (var attempt = 0; attempt < 10 && NativeMethods.GetForegroundWindow() == target; attempt++)
        {
            await Task.Delay(20);
        }

        _target = target;
        await RestoreTargetAsync();
    }

    public void Dispose() => NativeMethods.UnhookWinEvent(_hook);

    private void OnForegroundChanged(
        IntPtr hook,
        uint eventType,
        IntPtr window,
        int objectId,
        int childId,
        uint thread,
        uint time
    )
    {
        if (window == IntPtr.Zero || IsTray(window))
        {
            return;
        }

        _target = window;
        WindowActivated?.Invoke(window);
        if (window != _restoring)
        {
            UserSwitchedWindow?.Invoke();
        }
    }

    private static bool IsTray(IntPtr window)
    {
        var name = new StringBuilder(256);
        NativeMethods.GetClassName(window, name, name.Capacity);
        return TrayClasses.Contains(name.ToString());
    }
}
