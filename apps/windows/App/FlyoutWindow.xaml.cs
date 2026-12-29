using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

/// <summary>
/// The tray flyout. It never takes keyboard focus, so the selection being checked stays active.
/// </summary>
public partial class FlyoutWindow : Window
{
    private static readonly TimeSpan ResultDuration = TimeSpan.FromSeconds(8);
    private readonly LanguageCheckController _controller;
    private readonly Func<string> _keyHint;
    private readonly DispatcherTimer _hideTimer = new() { Interval = ResultDuration };

    /// <param name="keyHint">Names the keys that work while suggestions are shown.</param>
    public FlyoutWindow(LanguageCheckController controller, Func<string> keyHint)
    {
        InitializeComponent();
        _controller = controller;
        _keyHint = keyHint;
        _controller.PropertyChanged += (_, _) => Refresh();
        _hideTimer.Tick += (_, _) => Dismiss();
        MouseEnter += (_, _) => _hideTimer.Stop();
        MouseLeave += (_, _) => ScheduleHide();
        SizeChanged += (_, _) => MoveToCorner();
        Refresh();
    }

    public event Action? CheckRequested;
    public event Action? ApplyRequested;
    public event Action? UndoRequested;
    public event Action? SettingsRequested;
    public event Action? QuitRequested;

    public void Open(string shortcutLabel)
    {
        ShortcutLabel.Text = shortcutLabel;
        Show();
        MoveToCorner();
    }

    public void Dismiss()
    {
        Hide();
        _controller.Dismiss();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle).ToInt64();
        style |= NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow;
        NativeMethods.SetWindowLongPtr(handle, NativeMethods.GwlExStyle, new IntPtr(style));
        HwndSource.FromHwnd(handle)!.AddHook(PreventActivation);
    }

    private static IntPtr PreventActivation(IntPtr window, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        if (message != NativeMethods.WmMouseActivate)
        {
            return IntPtr.Zero;
        }

        handled = true;
        return NativeMethods.MaNoActivate;
    }

    private void Refresh()
    {
        var state = _controller.State;
        var shown = _controller.Suggestions;
        var presentation = Presentation.For(state, state is CheckState.Corrected ? shown.Count : null);
        StatusTitle.Text = presentation.Title;
        StatusDetail.Text = presentation.Detail;
        (StatusIcon.Text, var brush) = presentation.Tone switch
        {
            Tone.Success => ("\uE73E", "Success"),
            Tone.Caution => ("\uE7BA", "Caution"),
            Tone.Failure => ("\uE783", "Failure"),
            _ => ("\uE895", "Accent"),
        };
        StatusIcon.Foreground = (Brush)FindResource(brush);
        ConsentPanel.Visibility = VisibleWhen(state is CheckState.CorrectionConsentRequired);
        CorrectButton.Visibility = VisibleWhen(state is CheckState.OtherLanguage);
        CorrectionPanel.Visibility = VisibleWhen(shown.Count > 0);
        Suggestions.ItemsSource = shown.Select(SuggestionRow.For).ToList();
        ApplyButton.Visibility = VisibleWhen(_controller.CanApply);
        CopyButton.Visibility = VisibleWhen(_controller.CanApply);
        CopyButton.Content = "Kopeeri";
        KeyHint.Text = _keyHint();
        KeyHint.Visibility = VisibleWhen(_controller.CanApply && KeyHint.Text.Length > 0);
        ShortcutLabel.Visibility = VisibleWhen(!_controller.CanApply); // The shortcut applies the suggestions then.
        UndoButton.Visibility = VisibleWhen(state is CheckState.Applied { CanUndo: true });
        CheckButton.IsEnabled =
            state is not (CheckState.Checking or CheckState.Correcting or CheckState.Applying or CheckState.Undoing);
        UIElementAutomationPeer
            .CreatePeerForElement(StatusTitle)
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        ScheduleHide();
    }

    private static Visibility VisibleWhen(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;

    private void ScheduleHide()
    {
        _hideTimer.Stop();
        var isResult =
            _controller.State
                is CheckState.OtherLanguage
                    or CheckState.Blocked
                    or CheckState.CorrectionFailed
                    or CheckState.Applied
                    or CheckState.Undone
                    or CheckState.Corrected { Result.Suggestions.Count: 0 }
                || (_controller.State is CheckState.Corrected && _controller.Suggestions.Count == 0);
        if (isResult && !IsMouseOver)
        {
            _hideTimer.Start();
        }
    }

    private void MoveToCorner()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 12;
        Top = area.Bottom - ActualHeight - 12;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Dismiss();

    private void OnCheck(object sender, RoutedEventArgs e) => CheckRequested?.Invoke();

    private async void OnCorrect(object sender, RoutedEventArgs e) => await _controller.CorrectAnywayAsync();

    private void OnCopyCorrected(object sender, RoutedEventArgs e)
    {
        if (_controller.CorrectedText is not { } text)
        {
            return;
        }

        try
        {
            Clipboard.SetText(EmbeddedObjects.Remove(text));
            CopyButton.Content = "Kopeeritud";
        }
        catch (ExternalException)
        {
            CopyButton.Content = "Lõikelaud on hõivatud. Proovi uuesti";
        }
    }

    private void OnApply(object sender, RoutedEventArgs e) => ApplyRequested?.Invoke();

    private void OnUndo(object sender, RoutedEventArgs e) => UndoRequested?.Invoke();

    private void OnDismissSuggestion(object sender, RoutedEventArgs e) =>
        _controller.DismissSuggestion((int)((FrameworkElement)sender).Tag);

    private void OnAddWord(object sender, RoutedEventArgs e)
    {
        try
        {
            _controller.AddToDictionary((int)((FrameworkElement)sender).Tag);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusDetail.Text = "Sõna ei saanud sõnastikku salvestada.";
        }
    }

    private void OnQuit(object sender, RoutedEventArgs e) => QuitRequested?.Invoke();

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        Dismiss();
        SettingsRequested?.Invoke();
    }

    private void OnGrantConsent(object sender, RoutedEventArgs e)
    {
        try
        {
            _controller.GrantConsent();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusDetail.Text = "Luba ei saanud salvestada. Teksti ei saadeta.";
            return;
        }

        CheckRequested?.Invoke();
    }
}

/// <summary>One suggestion as the flyout shows it.</summary>
internal sealed record SuggestionRow(
    int Index,
    string Before,
    string After,
    string Explanation,
    string KindName,
    Brush KindBrush,
    Visibility WordVisibility,
    SuggestionContext? Context
)
{
    public Visibility ContextVisibility => Context is null ? Visibility.Collapsed : Visibility.Visible;

    public string Description => $"{KindName}: {Before} → {After}. {Explanation}";

    public static SuggestionRow For(ShownSuggestion shown)
    {
        var suggestion = shown.Suggestion;
        var (name, brush) = suggestion.Kind switch
        {
            SuggestionKind.Spelling => ("Õigekiri", "Failure"),
            SuggestionKind.Punctuation => ("Kirjavahemärgid", "Caution"),
            SuggestionKind.Grammar => ("Grammatika", "Accent"),
            _ => ("Sõnastus", "Wording"),
        };
        return new SuggestionRow(
            shown.Index,
            suggestion.Before,
            suggestion.After,
            suggestion.Explanation,
            name,
            (Brush)Application.Current.FindResource(brush),
            suggestion.IsSingleWord ? Visibility.Visible : Visibility.Collapsed,
            suggestion.Context
        );
    }
}
