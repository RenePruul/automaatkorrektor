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
        ConsentPanel.Visibility = state is CheckState.ConsentRequired ? Visibility.Visible : Visibility.Collapsed;
        CheckButton.IsEnabled = state is not CheckState.Checking;
        UIElementAutomationPeer
            .CreatePeerForElement(StatusTitle)
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        ScheduleHide();
    }

    private void ScheduleHide()
    {
        _hideTimer.Stop();
        var isResult = _controller.State is CheckState.Verdict or CheckState.Blocked or CheckState.Failed;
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
