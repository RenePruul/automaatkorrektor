using System.Windows.Automation;
using System.Windows.Automation.Text;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>Exposes the focused UI Automation element to the rules in <see cref="SelectedTextReader"/>.</summary>
internal sealed class UiaFocusedElement(AutomationElement element) : IFocusedElement
{
    public static readonly SupportedApplications Applications = new(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
    );

    public const string Firefox = "Gecko";
    private const string Chrome = "Chrome";
    private readonly AutomationElement _element = element;

    public static UiaFocusedElement? Current() =>
        AutomationElement.FocusedElement is { } element ? new UiaFocusedElement(element) : null;

    public int ProcessId => _element.Current.ProcessId;

    public bool IsSupportedApplication => Applications.IsSupported(ProcessInspector.ExecutablePath(ProcessId));

    public bool IsElevated => ProcessInspector.IsElevatedAboveCurrent(ProcessId);

    public bool IsPassword => _element.Current.IsPassword;

    public bool IsFocusedTextField
    {
        get
        {
            var current = _element.Current;
            return current.HasKeyboardFocus
                && current.IsEnabled
                && (
                    current.ControlType == ControlType.Edit
                    || current.ControlType == ControlType.Document
                    || IsBrowserEditor(current)
                );
        }
    }

    /// <summary>
    /// True once a concrete field has focus. Until Firefox tracks focus it reports the whole page.
    /// </summary>
    public bool IsInsidePage
    {
        get
        {
            var current = _element.Current;
            return current.HasKeyboardFocus
                && (current.ControlType == ControlType.Edit || IsBrowserEditor(current));
        }
    }

    /// <summary>
    /// The address of the page whose frame holds the field, or null when there is no such frame.
    /// Firefox reports a blank frame with the address of its page; Chrome reports "about:blank".
    /// </summary>
    public string? FrameAddress
    {
        get
        {
            var isInsideBlankFrame = false;
            for (var element = _element; element is not null; element = TreeWalker.RawViewWalker.GetParent(element))
            {
                var current = element.Current;
                if (
                    current.ControlType != ControlType.Document
                    || !IsBrowserContent(current)
                    || !element.TryGetCurrentPattern(ValuePattern.Pattern, out var value)
                )
                {
                    continue;
                }

                var address = ((ValuePattern)value).Current.Value;
                if (current.FrameworkId == Firefox || isInsideBlankFrame)
                {
                    return address;
                }

                if (address != "about:blank")
                {
                    return null;
                }

                isInsideBlankFrame = true;
            }

            return null;
        }
    }

    /// <summary>The browser itself answered, rather than Windows on behalf of its window.</summary>
    public bool IsBrowserFocus => _element.Current is { HasKeyboardFocus: true } current && IsBrowserContent(current);

    /// <summary>The page has reached the accessibility tree.</summary>
    public bool HasName => _element.Current.Name.Length > 0;

    // An editable area without a textbox role is a group. IsReadOnly still rejects ordinary groups.
    private static bool IsBrowserEditor(AutomationElement.AutomationElementInformation current) =>
        IsBrowserContent(current) && current.ControlType == ControlType.Group;

    private static bool IsBrowserContent(AutomationElement.AutomationElementInformation current) =>
        current.FrameworkId is Firefox or Chrome;

    public ISelectedRange? GetSelection()
    {
        if (!_element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
        {
            throw new SelectionException(SelectionProblem.UnsupportedField);
        }

        var text = (TextPattern)pattern;
        if (text.SupportedTextSelection == SupportedTextSelection.None)
        {
            return null;
        }

        return text.GetSelection() is [var range] ? new SelectedRange(_element, range) : null;
    }

    public ISelectedRange? GetAll()
    {
        if (!_element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) || !IsForWriting())
        {
            return null;
        }

        var text = (TextPattern)pattern;
        return text.GetSelection().All(range => new SelectedRange(_element, range).IsEmpty)
            ? new SelectedRange(_element, text.DocumentRange)
            : null;
    }

    /// <summary>False for a web page itself and for the address bar and other fields of the browser.</summary>
    private bool IsForWriting()
    {
        var current = _element.Current;
        if (!Applications.IsBrowser(ProcessInspector.ExecutablePath(current.ProcessId)))
        {
            return true;
        }

        if (!IsInsidePage)
        {
            return false;
        }

        for (
            var parent = TreeWalker.RawViewWalker.GetParent(_element);
            parent is not null;
            parent = TreeWalker.RawViewWalker.GetParent(parent)
        )
        {
            var above = parent.Current;
            if (above.ControlType == ControlType.Document && IsBrowserContent(above))
            {
                return true;
            }
        }

        return false;
    }

    public bool IsSameAs(IFocusedElement other) =>
        other is UiaFocusedElement uia && Automation.Compare(_element, uia._element);

    private sealed class SelectedRange(AutomationElement element, TextPatternRange range) : ISelectedRange
    {
        public bool IsEmpty =>
            range.CompareEndpoints(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End) == 0;

        public bool IsReadOnly
        {
            get
            {
                if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
                {
                    return ((ValuePattern)value).Current.IsReadOnly;
                }

                return range.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is not false;
            }
        }

        public string GetText(int maximumLength) => SelectionPieces.Read(range, maximumLength).Text;
    }
}
