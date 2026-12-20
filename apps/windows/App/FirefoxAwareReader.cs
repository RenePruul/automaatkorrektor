using System.Windows.Automation;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>
/// Firefox starts its accessibility support on the first request, and from then on reports
/// only changes of focus and selection. Support is therefore requested as soon as Firefox
/// becomes active, and the first check in each Firefox process refreshes a missed focus.
/// </summary>
internal sealed class FirefoxAwareReader : ISelectionReader
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SelectionTimeout = TimeSpan.FromSeconds(1);
    private readonly ISelectionReader _reader;
    private readonly ForegroundTracker _foreground;
    private readonly Func<IntPtr> _helperWindow;
    private uint _requestedProcess;
    private uint _readyProcess;

    public FirefoxAwareReader(ISelectionReader reader, ForegroundTracker foreground, Func<IntPtr> helperWindow)
    {
        _reader = reader;
        _foreground = foreground;
        _helperWindow = helperWindow;
        foreground.WindowActivated += RequestSupport;
        RequestSupport(NativeMethods.GetForegroundWindow());
    }

    public async Task<string> ReadAsync(CancellationToken cancellation)
    {
        var window = NativeMethods.GetForegroundWindow();
        if (FirefoxProcess(window) is not { } process || process == _readyProcess)
        {
            return await _reader.ReadAsync(cancellation);
        }

        if (!await PrepareAsync(window, cancellation))
        {
            return await _reader.ReadAsync(cancellation);
        }

        _readyProcess = process;

        // Firefox announces the selection slightly later than the focus.
        var deadline = DateTime.UtcNow + SelectionTimeout;
        while (true)
        {
            try
            {
                return await _reader.ReadAsync(cancellation);
            }
            catch (SelectionException error) when (error.Problem == SelectionProblem.NoSelection)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    throw new SelectionException(SelectionProblem.ReselectionNeeded);
                }
            }

            await Task.Delay(75, cancellation);
        }
    }

    /// <summary>True when the text area of a Google Docs document has focus in Firefox.</summary>
    public static async Task<bool> IsGoogleDocsFocusedAsync(CancellationToken cancellation) =>
        FirefoxProcess(NativeMethods.GetForegroundWindow()) is { } process
        && await IsTrueAsync(
            element =>
                element.ProcessId == process
                && element.IsInsidePage
                && !element.IsPassword
                && GoogleDocs.IsDocumentAddress(element.PageAddress),
            cancellation
        );

    /// <summary>Asks only for the focused element, which is enough to start the support.</summary>
    private async void RequestSupport(IntPtr window)
    {
        if (FirefoxProcess(window) is { } process && process != _requestedProcess)
        {
            // A new Firefox window appears before Firefox can answer, so ask until it does.
            _requestedProcess = process;
            var answered = await WaitForAsync(
                element => element.ProcessId == process && element.IsFirefoxFocus,
                StartTimeout,
                CancellationToken.None
            );
            if (!answered && _requestedProcess == process)
            {
                _requestedProcess = 0; // Try again the next time Firefox becomes active.
            }
        }
    }

    private static uint? FirefoxProcess(IntPtr window)
    {
        _ = NativeMethods.GetWindowThreadProcessId(window, out var process);
        return UiaFocusedElement.Applications.IsFirefox(ProcessInspector.ExecutablePath((int)process))
            ? process
            : null;
    }

    /// <returns>True when Firefox reports the focused field.</returns>
    private async Task<bool> PrepareAsync(IntPtr window, CancellationToken cancellation)
    {
        await WaitForAsync(element => element.IsInsidePage || element.HasName, StepTimeout, cancellation);
        if (await IsTrueAsync(element => element.IsInsidePage, cancellation))
        {
            return true;
        }

        if (NativeMethods.GetForegroundWindow() != window)
        {
            return false; // The user moved on; do not pull them back.
        }

        await _foreground.RefocusAsync(window, _helperWindow());
        return await WaitForAsync(element => element.IsInsidePage, StepTimeout, cancellation);
    }

    private static async Task<bool> WaitForAsync(
        Func<UiaFocusedElement, bool> condition,
        TimeSpan timeout,
        CancellationToken cancellation
    )
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (await IsTrueAsync(condition, cancellation))
            {
                return true;
            }

            await Task.Delay(75, cancellation);
        }

        return false;
    }

    private static async Task<bool> IsTrueAsync(
        Func<UiaFocusedElement, bool> condition,
        CancellationToken cancellation
    )
    {
        try
        {
            return await Task.Run(
                    () => UiaFocusedElement.Current() is { } element && condition(element),
                    cancellation
                )
                .WaitAsync(StepTimeout, cancellation);
        }
        catch (Exception error)
            when (error is ElementNotAvailableException or TimeoutException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }
}
