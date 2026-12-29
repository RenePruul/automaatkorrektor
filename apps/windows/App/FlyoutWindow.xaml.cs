using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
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
    private readonly ErrorLog _log;
    private readonly DispatcherTimer _hideTimer = new() { Interval = ResultDuration };

    /// <param name="keyHint">Names the keys that work while suggestions are shown.</param>
    public FlyoutWindow(LanguageCheckController controller, Func<string> keyHint, ErrorLog log)
    {
        InitializeComponent();
        _controller = controller;
        _keyHint = keyHint;
        _log = log;
        _controller.PropertyChanged += (_, _) => Refresh();
        _hideTimer.Tick += (_, _) => Dismiss();
        MouseEnter += (_, _) => _hideTimer.Stop();
        MouseLeave += (_, _) => ScheduleHide();
        SizeChanged += (_, _) => MoveToCorner();
        Refresh();
    }

    public event Action? CheckRequested;
    public event Action? ApplyRequested;
    public event Action<int>? ApplySuggestionRequested;
    public event Action? UndoRequested;
    public event Action? SettingsRequested;
    public event Action? QuitRequested;

    /// <param name="isShortcutActive">False when another application uses the shortcut.</param>
    public void Open(string? shortcut, bool isShortcutActive)
    {
        var canPress = shortcut is not null && isShortcutActive;
        GuidePress.Text = canPress ? "Vajuta" : "Vajuta allpool „Paranda tekst“.";
        GuideKeys.Visibility = VisibleWhen(canPress);
        GuideShortcut.Text = shortcut;
        ShortcutLabel.Text = shortcut is null || isShortcutActive ? shortcut : "kiirklahv on hõivatud";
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
        Guide.Visibility = VisibleWhen(state is CheckState.Ready);
        Status.Visibility = VisibleWhen(state is not CheckState.Ready);
        ConsentPanel.Visibility = VisibleWhen(state is CheckState.CorrectionConsentRequired);
        CorrectButton.Visibility = VisibleWhen(state is CheckState.OtherLanguage);
        CorrectionPanel.Visibility = VisibleWhen(shown.Count > 0);
        Suggestions.ItemsSource = shown
            .Select(suggestion => SuggestionRow.For(suggestion, _controller.CorrectedText is not null))
            .ToList();
        SuggestionScroll.MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 260, 160, 460);
        CorrectionPanel.IsEnabled = state is not CheckState.Applying; // One suggestion is being put into the text.
        ApplyButton.Visibility = VisibleWhen(_controller.CorrectedText is not null && shown.Count > 1);
        CopyButton.Visibility = VisibleWhen(_controller.CorrectedText is not null);
        CopyButton.Margin = new Thickness(shown.Count > 1 ? 8 : 0, 0, 0, 0);
        CopyButton.Content = "Kopeeri";
        KeyHint.Text = _keyHint();
        KeyHint.Visibility = VisibleWhen(_controller.CorrectedText is not null && KeyHint.Text.Length > 0);
        Menu.Visibility = VisibleWhen(shown.Count == 0); // The suggestions need the room.
        UndoButton.Visibility = VisibleWhen(_controller.CanUndo);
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
        const double Gap = 2; // The window has an empty edge of 10 for its shadow.
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - Gap;
        Top = area.Bottom - ActualHeight - Gap;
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

    private void OnApplySuggestion(object sender, RoutedEventArgs e) =>
        ApplySuggestionRequested?.Invoke((int)((FrameworkElement)sender).Tag);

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
            _log.Write(error);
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
            _log.Write(error);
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
    Visibility ApplyVisibility,
    string Left,
    string Right
)
{
    // Rows with equal values would share one entry in UI Automation, and screen readers would miss some.
    public bool Equals(SuggestionRow? other) => ReferenceEquals(this, other);

    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);

    public Visibility ExplanationVisibility =>
        string.IsNullOrWhiteSpace(Explanation) ? Visibility.Collapsed : Visibility.Visible;

    public string Description => $"{KindName}: {Before} → {After}. {Explanation}";

    public static SuggestionRow For(ShownSuggestion shown, bool canApply)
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
            canApply ? Visibility.Visible : Visibility.Collapsed,
            suggestion.Context?.Left ?? "",
            suggestion.Context?.Right ?? ""
        );
    }
}
