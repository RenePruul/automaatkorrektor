using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

public partial class App : Application
{
    /// <summary>Lets tests run with their own settings, also beside the user's copy.</summary>
    private const string DataDirectoryVariable = "AUTOMAATKORREKTOR_DATA_DIR";

    private Mutex? _singleInstance;
    private SettingsStore _settings = null!;
    private LanguageApiClient _api = null!;
    private TartuNlpCorrector _corrector = null!;
    private ClipboardPaster _paster = null!;
    private LanguageCheckController _controller = null!;
    private GlobalHotkey _hotkey = null!;
    private ForegroundTracker _foreground = null!;
    private FlyoutWindow _flyout = null!;
    private TrayIcon _tray = null!;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var testDirectory = Environment.GetEnvironmentVariable(DataDirectoryVariable);
        var instanceName = testDirectory is null ? "ee.elle.Automaatkorrektor" : "ee.elle.Automaatkorrektor.Test";
        _singleInstance = new Mutex(true, @"Local\" + instanceName, out var isFirst);
        if (!isFirst)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            MessageBox.Show(
                "Automaatkorrektor juba töötab. Leiad selle tegumiribalt kella kõrvalt.",
                "Automaatkorrektor"
            );
            Shutdown();
            return;
        }

        var directory =
            testDirectory
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Automaatkorrektor"
            );
        _settings = new SettingsStore(Path.Combine(directory, "settings.json"));
        _api = new LanguageApiClient();
        _corrector = new TartuNlpCorrector();
        _foreground = new ForegroundTracker();
        var helperWindow = () => new WindowInteropHelper(_flyout).Handle;
        var reader = new GoogleDocsReader(
            new SelectedTextReader(UiaFocusedElement.Current),
            BrowserAwareReader.IsGoogleDocsFocusedAsync,
            () => _settings.Current.CopyFromGoogleDocs,
            new ClipboardSelectionCopier(helperWindow)
        );
        var selection = new BrowserAwareReader(reader, _foreground, helperWindow);
        _paster = new ClipboardPaster();
        _controller = new LanguageCheckController(
            _settings,
            selection,
            _api,
            _corrector,
            new SelectionReplacer(selection, _paster, BrowserAwareReader.IsGoogleDocsFocusedAsync)
        );

        _hotkey = new GlobalHotkey();
        _hotkey.TrySet(_settings.Current.Shortcut);
        _hotkey.Pressed += OnHotkey;

        _flyout = new FlyoutWindow(_controller);
        _flyout.CheckRequested += OnCheckFromFlyout;
        _flyout.ApplyRequested += OnApplyFromFlyout;
        _flyout.SettingsRequested += ShowSettings;
        _flyout.QuitRequested += Shutdown;

        _foreground.UserSwitchedWindow += () =>
        {
            if (_flyout.IsVisible)
            {
                _flyout.Dismiss();
            }
        };
        _tray = new TrayIcon(ToggleFlyout);

        // The first UI Automation call loads its libraries; do that before the first check.
        Task.Run(() => _ = AutomationElement.RootElement.Current.ProcessId);

        OpenFlyout();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_singleInstance is not null)
        {
            _tray.Dispose();
            _foreground.Dispose();
            _hotkey.Dispose();
            _api.Dispose();
            _corrector.Dispose();
            _paster.Dispose();
            _singleInstance.Dispose();
        }

        base.OnExit(e);
    }

    private void ToggleFlyout()
    {
        if (_flyout.IsVisible)
        {
            _flyout.Dismiss();
        }
        else
        {
            OpenFlyout();
        }
    }

    private void OpenFlyout() =>
        _flyout.Open(
            _settings.Current.Shortcut is not { } shortcut ? string.Empty
            : _hotkey.IsActive ? shortcut.Display
            : "kiirklahv on hõivatud"
        );

    private async void OnHotkey()
    {
        OpenFlyout();
        await _controller.CheckAsync();
    }

    private async void OnCheckFromFlyout()
    {
        await _foreground.RestoreTargetAsync();
        await _controller.CheckAsync();
    }

    private async void OnApplyFromFlyout()
    {
        await _foreground.RestoreTargetAsync();
        await _controller.ApplyAsync();
    }

    private void ShowSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settings, _hotkey);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        _settingsWindow.Activate();
    }
}
