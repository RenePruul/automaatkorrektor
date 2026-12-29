using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>One part of a replacement: optionally select something, then type over it.</summary>
/// <param name="Select">Selects the text to replace; null keeps the current selection.</param>
/// <param name="Check">Waits for the change and throws when it was not made as it should.</param>
internal sealed record PasteStep(Action? Select, string Text, Action? Check = null);

/// <summary>
/// Types text into the active window by pasting it, and then restores the clipboard. The text is
/// handed over only when the window asks for it, which also shows when the paste has happened.
/// Create it on the UI thread; call <see cref="Paste"/> on another thread.
/// </summary>
internal sealed class ClipboardPaster : IDisposable
{
    private const uint UnicodeText = 13;
    private static readonly TimeSpan PasteTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(2);
    private static readonly int[] ModifierKeys = [0x10, 0x11, 0x12, 0x5B, 0x5C];
    private readonly HwndSource _window;
    private readonly ManualResetEventSlim _rendered = new();
    private uint _targetProcess;
    private bool _renderedForOther;
    private readonly object _gate = new();
    private string? _pending;

    public ClipboardPaster()
    {
        var parameters = new HwndSourceParameters("AutomaatkorrektorClipboard")
        {
            ParentWindow = new IntPtr(-3),
            WindowStyle = 0, // The default style is visible and would take focus at startup.
        };
        _window = new HwndSource(parameters);
        _window.AddHook(OnMessage);
    }

    public IntPtr Handle => _window.Handle;

    /// <summary>Runs the steps in order while <paramref name="target"/> stays the active window.</summary>
    /// <exception cref="SelectionException">FocusChanged, CannotReplace or Unavailable before any change, PartlyChanged after.</exception>
    public void Paste(IntPtr target, IReadOnlyList<PasteStep> steps)
    {
        WaitForModifierRelease();
        var owner = Handle;
        _ = NativeMethods.GetWindowThreadProcessId(target, out var targetProcess);
        lock (_gate)
        {
            _targetProcess = targetProcess;
        }

        var previous = ClipboardSnapshot.Take(owner) ?? throw new SelectionException(SelectionProblem.Unavailable);
        var done = 0;
        try
        {
            foreach (var step in steps)
            {
                if (NativeMethods.GetForegroundWindow() != target)
                {
                    throw new SelectionException(SelectionProblem.FocusChanged);
                }

                step.Select?.Invoke();
                if (step.Text.Length == 0)
                {
                    Press([new(0x2E, false, isExtended: true), new(0x2E, true, isExtended: true)]);
                    Thread.Sleep(80);
                }
                else
                {
                    Offer(owner, step.Text);
                    Press([new(0x11, false), new(0x56, false), new(0x56, true), new(0x11, true)]);
                    WaitForPaste();

                    Thread.Sleep(60); // The window inserts the text after reading it.
                }

                step.Check?.Invoke();
                done++;
            }
        }
        catch (Exception error) when (done > 0 && error is not OperationCanceledException)
        {
            throw new SelectionException(SelectionProblem.PartlyChanged, error);
        }
        catch (Exception error) when (error is not SelectionException)
        {
            throw new SelectionException(SelectionProblem.Unavailable, error);
        }
        finally
        {
            lock (_gate)
            {
                _pending = null;
            }

            RestoreClipboard(previous, owner);
        }
    }

    /// <summary>
    /// Copies the selection of the active window during <see cref="Paste"/>, for checking what a step selected.
    /// Line breaks are returned as "\n".
    /// </summary>
    public string? CopySelection()
    {
        var sequence = NativeMethods.GetClipboardSequenceNumber();
        Press([new(0x11, false), new(0x43, false), new(0x43, true), new(0x11, true)]);
        var deadline = DateTime.UtcNow + CopyTimeout;
        while (NativeMethods.GetClipboardSequenceNumber() == sequence)
        {
            if (DateTime.UtcNow >= deadline)
            {
                return null;
            }

            Thread.Sleep(10);
        }

        // The browser fills the clipboard in several steps; wait until it has settled.
        uint copied;
        do
        {
            copied = NativeMethods.GetClipboardSequenceNumber();
            Thread.Sleep(40);
        } while (NativeMethods.GetClipboardSequenceNumber() != copied && DateTime.UtcNow < deadline);

        return ClipboardSnapshot.ReadText(Handle)?.Replace("\r\n", "\n");
    }

    /// <summary>Checks by copying whether exactly <paramref name="expected"/> is selected.</summary>
    public bool IsSelected(string expected)
    {
        var previous = ClipboardSnapshot.Take(Handle) ?? throw new SelectionException(SelectionProblem.Unavailable);
        try
        {
            return FieldText.IsSame(CopySelection(), expected.Replace("\r\n", "\n"));
        }
        finally
        {
            RestoreClipboard(previous, Handle);
        }
    }

    /// <summary>
    /// Checks by copying that the caret is right after <paramref name="expected"/>, then puts the
    /// caret and the clipboard back. For editors that do not show their text to other programs.
    /// </summary>
    public bool IsCaretAfter(string expected, int presses)
    {
        const ushort Left = 0x25;
        const ushort Right = 0x27;
        var previous = ClipboardSnapshot.Take(Handle) ?? throw new SelectionException(SelectionProblem.Unavailable);
        try
        {
            PressArrow(Left, presses, withShift: true);
            var copied = CopySelection();
            PressArrow(Right, 1, withShift: false);
            return copied == expected;
        }
        finally
        {
            RestoreClipboard(previous, Handle);
        }
    }

    /// <summary>Presses Ctrl+Z in <paramref name="target"/>.</summary>
    /// <exception cref="SelectionException">Another window is active; nothing was pressed.</exception>
    public static void PressUndo(IntPtr target) => PressWithControl(target, 0x5A);

    /// <summary>Presses Ctrl+Y in <paramref name="target"/>.</summary>
    /// <exception cref="SelectionException">Another window is active; nothing was pressed.</exception>
    public static void PressRedo(IntPtr target) => PressWithControl(target, 0x59);

    private static void PressWithControl(IntPtr target, ushort key)
    {
        if (NativeMethods.GetForegroundWindow() != target)
        {
            throw new SelectionException(SelectionProblem.FocusChanged);
        }

        Press([new(0x11, false), new(key, false), new(key, true), new(0x11, true)]);
    }

    /// <summary>Presses a navigation key a number of times, optionally with Shift held down.</summary>
    public static void PressArrow(ushort key, int count, bool withShift)
    {
        if (count <= 0)
        {
            return;
        }

        var keys = new List<NativeMethods.KeyboardInput>();
        if (withShift)
        {
            keys.Add(new(0x10, false));
        }

        for (var i = 0; i < count; i++)
        {
            keys.Add(new(key, false, isExtended: true));
            keys.Add(new(key, true, isExtended: true));
        }

        if (withShift)
        {
            keys.Add(new(0x10, true));
        }

        Press([.. keys]);
    }

    /// <summary>
    /// Waits until the target window has read the pasted text. When another program asks for it
    /// first, the target's own read can no longer be seen, so a fixed time is waited instead.
    /// </summary>
    private void WaitForPaste()
    {
        var deadline = DateTime.UtcNow + PasteTimeout;
        while (!_rendered.Wait(25))
        {
            bool isTakenByOther;
            lock (_gate)
            {
                isTakenByOther = _renderedForOther;
            }

            if (isTakenByOther)
            {
                Thread.Sleep(400);
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new SelectionException(SelectionProblem.Unavailable);
            }
        }
    }

    /// <summary>Puts the user's clipboard back, retrying while another program has it open.</summary>
    private static void RestoreClipboard(ClipboardSnapshot previous, IntPtr owner)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (previous.Restore(owner, NativeMethods.GetClipboardSequenceNumber()))
            {
                return;
            }

            Thread.Sleep(100);
        }
    }

    public void Dispose()
    {
        _window.Dispose();
        _rendered.Dispose();
    }

    /// <summary>Promises text without giving it, and keeps it out of clipboard history.</summary>
    private void Offer(IntPtr owner, string text)
    {
        lock (_gate)
        {
            _pending = text;
            _renderedForOther = false;
            _rendered.Reset();
        }

        for (var attempt = 0; ; attempt++)
        {
            if (NativeMethods.OpenClipboard(owner))
            {
                break;
            }

            if (attempt == 20)
            {
                throw new SelectionException(SelectionProblem.Unavailable);
            }

            Thread.Sleep(25);
        }

        try
        {
            if (!NativeMethods.EmptyClipboard())
            {
                throw new SelectionException(SelectionProblem.Unavailable);
            }

            NativeMethods.SetClipboardData(UnicodeText, IntPtr.Zero);
            ClipboardSnapshot.Write(NativeMethods.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"), new byte[4]);
            ClipboardSnapshot.Write(NativeMethods.RegisterClipboardFormat("CanIncludeInClipboardHistory"), new byte[4]);
            ClipboardSnapshot.Write(NativeMethods.RegisterClipboardFormat("CanUploadToCloudClipboard"), new byte[4]);
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == NativeMethods.WmRenderFormat && wParam == (IntPtr)UnicodeText)
        {
            Render();
            handled = true;
        }
        else if (message == NativeMethods.WmRenderAllFormats)
        {
            if (NativeMethods.OpenClipboard(window))
            {
                try
                {
                    if (NativeMethods.GetClipboardOwner() == window)
                    {
                        Render();
                    }
                }
                finally
                {
                    NativeMethods.CloseClipboard();
                }
            }

            handled = true;
        }

        return IntPtr.Zero;
    }

    /// <summary>Hands the promised text to the clipboard, which is already open.</summary>
    private void Render()
    {
        lock (_gate)
        {
            // An empty string keeps the promise when nothing is pending any more.
            var bytes = Encoding.Unicode.GetBytes((_pending ?? string.Empty) + "\0");
            ClipboardSnapshot.Write(UnicodeText, bytes);
            if (_pending is null)
            {
                return;
            }

            // Only a read by the target window shows that the paste happened, not one by a clipboard tool.
            var reader = NativeMethods.GetOpenClipboardWindow();
            var readerProcess = 0u;
            if (reader != IntPtr.Zero)
            {
                _ = NativeMethods.GetWindowThreadProcessId(reader, out readerProcess);
            }

            if (reader == IntPtr.Zero || readerProcess == _targetProcess)
            {
                _rendered.Set();
            }
            else
            {
                _renderedForOther = true;
            }
        }
    }

    /// <summary>Keys still held from the shortcut would change the meaning of the keys sent.</summary>
    public static void WaitForModifierRelease()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(3);
        while (ModifierKeys.Any(key => NativeMethods.GetAsyncKeyState(key) < 0))
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new SelectionException(SelectionProblem.Unavailable);
            }

            Thread.Sleep(15);
        }
    }

    private static void Press(NativeMethods.KeyboardInput[] keys) =>
        _ = NativeMethods.SendInput((uint)keys.Length, keys, Marshal.SizeOf<NativeMethods.KeyboardInput>());
}
