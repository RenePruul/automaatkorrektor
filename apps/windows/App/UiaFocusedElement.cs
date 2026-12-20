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
                    || IsFirefoxEditor(current)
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
                && (current.ControlType == ControlType.Edit || IsFirefoxEditor(current));
        }
    }

    /// <summary>The address of the page or frame around the field, or null outside web pages.</summary>
    public string? PageAddress
    {
        get
        {
            for (var element = _element; element is not null; element = TreeWalker.RawViewWalker.GetParent(element))
            {
                if (element.Current is { FrameworkId: "Gecko" } current && current.ControlType == ControlType.Document)
                {
                    return element.TryGetCurrentPattern(ValuePattern.Pattern, out var value)
                        ? ((ValuePattern)value).Current.Value
                        : null;
                }
            }

            return null;
        }
    }

    /// <summary>Firefox itself answered, rather than Windows on behalf of its window.</summary>
    public bool IsFirefoxFocus =>
        _element.Current is { FrameworkId: "Gecko", HasKeyboardFocus: true };

    /// <summary>The page has reached the accessibility tree.</summary>
    public bool HasName => _element.Current.Name.Length > 0;

    // An editable area without a textbox role is a group. IsReadOnly still rejects ordinary groups.
    private static bool IsFirefoxEditor(AutomationElement.AutomationElementInformation current) =>
        current.FrameworkId == "Gecko" && current.ControlType == ControlType.Group;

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

        public string GetText(int maximumLength) => range.GetText(maximumLength);
    }
}
