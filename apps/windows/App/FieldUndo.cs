using System.Runtime.InteropServices;
using System.Windows.Automation;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>
/// Takes corrections back with the application's own Ctrl+Z, but only while the text is exactly
/// as the corrections left it. Otherwise Ctrl+Z would remove what the user typed afterwards.
/// </summary>
internal static class FieldUndo
{
    private const int MaximumLength = 200_000;
    private static readonly TimeSpan ChangeTimeout = TimeSpan.FromSeconds(1);

    /// <summary>All text of the field, or null when it cannot be read or is very long.</summary>
    public static string? ReadAll(AutomationElement element)
    {
        try
        {
            var text = element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)
                ? ((TextPattern)pattern).DocumentRange.GetText(MaximumLength + 1)
                : null;
            return text?.Length <= MaximumLength ? text : null;
        }
        catch (Exception error)
            when (error
                    is ElementNotAvailableException
                        or InvalidOperationException
                        or TimeoutException
                        or COMException
            )
        {
            return null;
        }
    }

    /// <summary>Waits until the field shows something other than <paramref name="previous"/> and stays so.</summary>
    /// <param name="settledReads">How many equal reads in a row show that the text has settled.</param>
    /// <returns>The new text, or null when it did not change or settle in time.</returns>
    public static string? WaitForChange(AutomationElement element, string previous, int settledReads)
    {
        var deadline = DateTime.UtcNow + ChangeTimeout;
        string? last = null;
        var equalReads = 0;
        while (DateTime.UtcNow < deadline)
        {
            var text = ReadAll(element);
            equalReads = text == last ? equalReads + 1 : 0;
            if (text is not null && text != previous && equalReads >= settledReads)
            {
                return text;
            }

            last = text;
            Thread.Sleep(40);
        }

        return null;
    }

    /// <summary>The action that turns <paramref name="after"/> back into <paramref name="before"/>.</summary>
    public static Func<Task> Create(IntPtr window, string before, string after, int steps) =>
        () => Task.Run(() => Undo(window, before, after, steps));

    private static void Undo(IntPtr window, string before, string after, int steps)
    {
        var text = after;
        try
        {
            ClipboardPaster.WaitForModifierRelease();
            var element = AutomationElement.FocusedElement;
            if (NativeMethods.GetForegroundWindow() != window || ReadAll(element) != after)
            {
                throw new SelectionException(SelectionProblem.CannotUndo);
            }

            for (var step = 0; step < steps && text != before; step++)
            {
                ClipboardPaster.PressUndo(window);
                text = WaitForChange(element, text, settledReads: 1) ?? throw new SelectionException(SelectionProblem.CannotUndo);
            }
        }
        catch (Exception)
        {
            throw new SelectionException(
                text == after ? SelectionProblem.CannotUndo : SelectionProblem.PartlyUndone
            );
        }

        if (text != before)
        {
            throw new SelectionException(SelectionProblem.PartlyUndone);
        }
    }
}
