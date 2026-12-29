using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

public partial class App : Application
{
    /// <summary>Lets tests run with their own settings, also beside the user's copy.</summary>
    private const string DataDirectoryVariable = "AUTOMAATKORREKTOR_DATA_DIR";

    /// <summary>A second press right after the result appears was meant for the check, not for applying.</summary>
    private static readonly TimeSpan UnseenTime = TimeSpan.FromMilliseconds(700);

    private Mutex? _singleInstance;
    private SettingsStore _settings = null!;
    private TartuNlpCorrector _corrector = null!;
    private ClipboardPaster _paster = null!;
    private LanguageCheckController _controller = null!;
    private GlobalHotkey _hotkey = null!;
    private ForegroundTracker _foreground = null!;
    private FlyoutWindow _flyout = null!;
    private TrayIcon _tray = null!;
    private SettingsWindow? _settingsWindow;
    private Autostart _autostart = null!;
    private DateTime _suggestionsShownAt;
    private bool _wereSuggestionsShown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var testDirectory = Environment.GetEnvironmentVariable(DataDirectoryVariable);
        var instanceName = testDirectory is null ? "ee.elle.Automaatkorrektor" : "ee.elle.Automaatkorrektor.Test";
        _autostart = new Autostart(testDirectory is null ? "Automaatkorrektor" : "Automaatkorrektor.Test");
        var isAutostarted = e.Args.Contains(Autostart.Argument);
        _singleInstance = new Mutex(true, @"Local\" + instanceName, out var isFirst);
        if (!isFirst)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            if (!isAutostarted)
            {
                MessageBox.Show(
                    "Automaatkorrektor juba töötab. Leiad selle tegumiribalt kella kõrvalt.",
                    "Automaatkorrektor"
                );
            }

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
            new LanguageDetector(),
            _corrector,
            new SelectionReplacer(selection, _paster, BrowserAwareReader.IsGoogleDocsFocusedAsync)
        );

        _hotkey = new GlobalHotkey();
        _hotkey.TrySet(_settings.Current.Shortcut);
        _hotkey.Pressed += OnHotkey;
        _hotkey.EscapePressed += () => _flyout.Dismiss();

        // Before the flyout, so that its key hint already knows whether Esc works.
        _controller.PropertyChanged += (_, _) => OnResultChanged();

        _flyout = new FlyoutWindow(_controller, KeyHint);
        _flyout.CheckRequested += OnCheckFromFlyout;
        _flyout.ApplyRequested += OnApplyFromFlyout;
        _flyout.ApplySuggestionRequested += OnApplySuggestion;
        _flyout.UndoRequested += OnUndoFromFlyout;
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

        if (!isAutostarted)
        {
            OpenFlyout();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_singleInstance is not null)
        {
            _tray.Dispose();
            _foreground.Dispose();
            _hotkey.Dispose();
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
        if (_controller.CanApply && DateTime.UtcNow - _suggestionsShownAt < UnseenTime)
        {
            return;
        }

        OpenFlyout();
        await _controller.CheckOrApplyAsync();
    }

    /// <summary>
    /// Esc belongs to this application only while there is something to close. A replacement
    /// cannot be stopped half way, so Esc does nothing then.
    /// </summary>
    private void OnResultChanged()
    {
        _hotkey.SetEscape(
            _controller.State is not (CheckState.Ready or CheckState.Applying or CheckState.Undoing)
        );
        if (_controller.State is CheckState.Corrected && !_wereSuggestionsShown)
        {
            _suggestionsShownAt = DateTime.UtcNow;
        }

        // Those left after applying one have been on screen all along.
        _wereSuggestionsShown = _controller.State is CheckState.Corrected or CheckState.Applying;
    }

    /// <summary>The keys that work while suggestions are shown.</summary>
    private string KeyHint() =>
        string.Join(
            " · ",
            new[]
            {
                _hotkey.IsActive ? $"{_hotkey.Shortcut!.Display} parandab{(_controller.Suggestions.Count > 1 ? " kõik" : "")}" : null,
                _hotkey.IsEscapeActive ? "Esc sulgeb" : null,
            }.OfType<string>()
        );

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

    private async void OnApplySuggestion(int index)
    {
        await _foreground.RestoreTargetAsync();
        await _controller.ApplySuggestionAsync(index);
    }

    private async void OnUndoFromFlyout()
    {
        await _foreground.RestoreTargetAsync();
        await _controller.UndoAsync();
    }

    private void ShowSettings()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settings, _hotkey, _autostart);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        _settingsWindow.Activate();
    }
}
