using System.Runtime.InteropServices;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>Presses Ctrl+C in the active window and then restores the clipboard.</summary>
internal sealed class ClipboardSelectionCopier(Func<IntPtr> clipboardOwner) : ISelectionCopier
{
    private static readonly TimeSpan KeyReleaseTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CopyTimeout = TimeSpan.FromSeconds(1);
    private static readonly int[] ModifierKeys = [0x10, 0x11, 0x12, 0x5B, 0x5C];
    private readonly SemaphoreSlim _oneAtATime = new(1);

    public async Task<string?> CopyAsync(CancellationToken cancellation)
    {
        var owner = clipboardOwner();
        var window = NativeMethods.GetForegroundWindow();
        await _oneAtATime.WaitAsync(cancellation);
        try
        {
            // A shortcut that is still held down would turn Ctrl+C into another command.
            var deadline = DateTime.UtcNow + KeyReleaseTimeout;
            while (ModifierKeys.Any(key => NativeMethods.GetAsyncKeyState(key) < 0))
            {
                if (DateTime.UtcNow >= deadline)
                {
                    throw new SelectionException(SelectionProblem.Unavailable);
                }

                await Task.Delay(15, cancellation);
            }

            // From here on the clipboard must be restored, so the work is no longer cancellable.
            return await Task.Run(() => Copy(window, owner), CancellationToken.None);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private static string? Copy(IntPtr window, IntPtr owner)
    {
        var previous = ClipboardSnapshot.Take(owner) ?? throw new SelectionException(SelectionProblem.Unavailable);
        var sequence = NativeMethods.GetClipboardSequenceNumber();
        if (NativeMethods.GetForegroundWindow() != window)
        {
            throw new SelectionException(SelectionProblem.FocusChanged);
        }

        PressCopy();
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

        try
        {
            return ClipboardSnapshot.ReadText(owner);
        }
        finally
        {
            previous.Restore(owner, copied);
        }
    }

    private static void PressCopy()
    {
        const ushort Control = 0x11;
        const ushort C = 0x43;
        NativeMethods.KeyboardInput[] keys = [new(Control, false), new(C, false), new(C, true), new(Control, true)];
        _ = NativeMethods.SendInput((uint)keys.Length, keys, Marshal.SizeOf<NativeMethods.KeyboardInput>());
    }
}
