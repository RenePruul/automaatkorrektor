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
    private readonly DispatcherTimer _hideTimer = new() { Interval = ResultDuration };

    public FlyoutWindow(LanguageCheckController controller)
    {
        InitializeComponent();
        _controller = controller;
        _controller.PropertyChanged += (_, _) => Refresh();
        _hideTimer.Tick += (_, _) => Dismiss();
        MouseEnter += (_, _) => _hideTimer.Stop();
        MouseLeave += (_, _) => ScheduleHide();
        SizeChanged += (_, _) => MoveToCorner();
        Refresh();
    }

    public event Action? CheckRequested;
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
        var presentation = Presentation.For(state);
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
        ConsentPanel.Visibility = VisibleWhen(
            state is CheckState.ConsentRequired or CheckState.CorrectionConsentRequired
        );
        ConsentNote.Text =
            state is CheckState.CorrectionConsentRequired
                ? "Luba salvestatakse ja seda saab seadetes muuta. Tekst saadetakse alles siis, kui küsid parandusi uuesti."
                : "Luba salvestatakse. Teksti ei saadeta enne järgmist eraldi kontrolli.";
        CorrectButton.Visibility = VisibleWhen(_controller.CanCorrect);
        var result = (state as CheckState.Corrected)?.Result;
        CorrectionPanel.Visibility = VisibleWhen(result is { Suggestions.Count: > 0 });
        Suggestions.ItemsSource = result?.Suggestions;
        CopyButton.Visibility = VisibleWhen(result?.CorrectedText is not null);
        CopyButton.Content = "Kopeeri parandatud tekst";
        CheckButton.IsEnabled = state is not (CheckState.Checking or CheckState.Correcting);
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
                is CheckState.Verdict
                    or CheckState.Blocked
                    or CheckState.Failed
                    or CheckState.CorrectionFailed
                    or CheckState.Corrected { Result.Suggestions.Count: 0 };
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

    private async void OnCorrect(object sender, RoutedEventArgs e) => await _controller.CorrectAsync();

    private void OnCopyCorrected(object sender, RoutedEventArgs e)
    {
        if (_controller.State is not CheckState.Corrected { Result.CorrectedText: { } text })
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            CopyButton.Content = "Kopeeritud";
        }
        catch (ExternalException)
        {
            CopyButton.Content = "Lõikelaud on hõivatud. Proovi uuesti";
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
        }
    }
}
