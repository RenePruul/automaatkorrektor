using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>One part of a replacement: optionally select something, then type over it.</summary>
/// <param name="Select">Selects the text to replace; null keeps the current selection.</param>
internal sealed record PasteStep(Action? Select, string Text);

/// <summary>
/// Types text into the active window by pasting it, and then restores the clipboard. The text is
/// handed over only when the window asks for it, which also shows when the paste has happened.
/// Create it on the UI thread; call <see cref="Paste"/> on another thread.
/// </summary>
internal sealed class ClipboardPaster : IDisposable
{
    private const uint UnicodeText = 13;
    private static readonly TimeSpan PasteTimeout = TimeSpan.FromSeconds(2);
    private static readonly int[] ModifierKeys = [0x10, 0x11, 0x12, 0x5B, 0x5C];
    private readonly HwndSource _window;
    private readonly ManualResetEventSlim _rendered = new();
    private readonly object _gate = new();
    private string? _pending;

    public ClipboardPaster()
    {
        var parameters = new HwndSourceParameters("AutomaatkorrektorClipboard") { ParentWindow = new IntPtr(-3) };
        _window = new HwndSource(parameters);
        _window.AddHook(OnMessage);
    }

    public IntPtr Handle => _window.Handle;

    /// <summary>Runs the steps in order while <paramref name="target"/> stays the active window.</summary>
    /// <exception cref="SelectionException">FocusChanged or Unavailable before any change, PartlyChanged after.</exception>
    public void Paste(IntPtr target, IReadOnlyList<PasteStep> steps)
    {
        WaitForModifierRelease();
        var owner = Handle;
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

                    // A clipboard tool may take the text first; then the paste cannot be seen.
                    var isTaken = _rendered.IsSet;
                    _rendered.Reset();
                    Press([new(0x11, false), new(0x56, false), new(0x56, true), new(0x11, true)]);
                    if (isTaken)
                    {
                        Thread.Sleep(400);
                    }
                    else if (!_rendered.Wait(PasteTimeout))
                    {
                        throw new SelectionException(SelectionProblem.Unavailable);
                    }

                    Thread.Sleep(60); // The window inserts the text after reading it.
                }

                done++;
            }
        }
        catch (Exception error) when (done > 0 && error is not OperationCanceledException)
        {
            throw new SelectionException(SelectionProblem.PartlyChanged);
        }
        catch (Exception error) when (error is not SelectionException)
        {
            throw new SelectionException(SelectionProblem.Unavailable);
        }
        finally
        {
            lock (_gate)
            {
                _pending = null;
            }

            previous.Restore(owner, NativeMethods.GetClipboardSequenceNumber());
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
            if (_pending is not null)
            {
                _rendered.Set();
            }
        }
    }

    private static void WaitForModifierRelease()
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
