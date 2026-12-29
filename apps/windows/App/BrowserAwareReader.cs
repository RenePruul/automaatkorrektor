using System.Windows.Automation;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>
/// Browsers start their accessibility support on the first request, so it is requested as soon
/// as a browser becomes active. Firefox then reports only changes of focus and selection;
/// the first check in each Firefox process therefore refreshes a missed focus.
/// </summary>
internal sealed class BrowserAwareReader : ISelectionReader
{
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SelectionTimeout = TimeSpan.FromSeconds(1);
    private readonly ISelectionReader _reader;
    private readonly ForegroundTracker _foreground;
    private readonly Func<IntPtr> _helperWindow;
    private readonly HashSet<uint> _requestedProcesses = [];
    private readonly HashSet<uint> _readyProcesses = [];

    public BrowserAwareReader(ISelectionReader reader, ForegroundTracker foreground, Func<IntPtr> helperWindow)
    {
        _reader = reader;
        _foreground = foreground;
        _helperWindow = helperWindow;
        foreground.WindowActivated += RequestSupport;
        RequestSupport(NativeMethods.GetForegroundWindow());
    }

    /// <summary>
    /// Firefox can leave out the text around images the first time it is asked, so a selection
    /// with images is read until it stays the same.
    /// </summary>
    public Task<string> ReadAsync(CancellationToken cancellation, int maximumLength = SelectedTextReader.MaximumLength) =>
        ReadSettledAsync(() => ReadOnceAsync(cancellation, maximumLength), cancellation);

    /// <summary>The selection is always read first, which prepares the browser.</summary>
    public Task<string> ReadFieldAsync(CancellationToken cancellation, int maximumLength = SelectedTextReader.MaximumLength) =>
        ReadSettledAsync(() => _reader.ReadFieldAsync(cancellation, maximumLength), cancellation);

    private static async Task<string> ReadSettledAsync(Func<Task<string>> read, CancellationToken cancellation)
    {
        var text = await read();
        for (var attempt = 0; attempt < 5 && text.Contains(EmbeddedObjects.Placeholder); attempt++)
        {
            await Task.Delay(100, cancellation);
            var again = await read();
            if (again == text)
            {
                break;
            }

            text = again;
        }

        return text;
    }

    private async Task<string> ReadOnceAsync(CancellationToken cancellation, int maximumLength)
    {
        var window = NativeMethods.GetForegroundWindow();
        if (BrowserProcess(window) is not { } process || _readyProcesses.Contains(process))
        {
            return await _reader.ReadAsync(cancellation, maximumLength);
        }

        if (!await PrepareAsync(window, process, cancellation))
        {
            return await _reader.ReadAsync(cancellation, maximumLength);
        }

        _readyProcesses.Add(process);

        // The browser announces the selection slightly later than the focus.
        var deadline = DateTime.UtcNow + SelectionTimeout;
        while (true)
        {
            try
            {
                return await _reader.ReadAsync(cancellation, maximumLength);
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

    /// <summary>True when the text area of a Google Docs document has focus in a browser.</summary>
    public static async Task<bool> IsGoogleDocsFocusedAsync(CancellationToken cancellation) =>
        BrowserProcess(NativeMethods.GetForegroundWindow()) is { } process
        && await IsTrueAsync(
            element =>
                element.ProcessId == process
                && element.IsInsidePage
                && !element.IsPassword
                && GoogleDocs.IsDocumentAddress(element.FrameAddress),
            cancellation
        );

    /// <summary>Asks only for the focused element, which is enough to start the support.</summary>
    private async void RequestSupport(IntPtr window)
    {
        if (BrowserProcess(window) is { } process && _requestedProcesses.Add(process))
        {
            // A new window appears before the browser can answer, so ask until it does.
            var answered = await WaitForAsync(
                element => element.ProcessId == process && element.IsBrowserFocus,
                StartTimeout,
                CancellationToken.None
            );
            if (!answered)
            {
                _requestedProcesses.Remove(process); // Try again the next time the browser becomes active.
            }
        }
    }

    private static uint? BrowserProcess(IntPtr window)
    {
        _ = NativeMethods.GetWindowThreadProcessId(window, out var process);
        return UiaFocusedElement.Applications.IsBrowser(ProcessInspector.ExecutablePath((int)process))
            ? process
            : null;
    }

    /// <returns>True when the browser reports the focused field.</returns>
    private async Task<bool> PrepareAsync(IntPtr window, uint process, CancellationToken cancellation)
    {
        if (!UiaFocusedElement.Applications.IsFirefox(ProcessInspector.ExecutablePath((int)process)))
        {
            return await WaitForAsync(element => element.IsBrowserFocus, StepTimeout, cancellation);
        }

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
