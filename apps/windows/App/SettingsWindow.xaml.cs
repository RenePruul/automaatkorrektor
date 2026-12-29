using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

public partial class SettingsWindow : Window
{
    private readonly SettingsStore _settings;
    private readonly GlobalHotkey _hotkey;
    private readonly Autostart _autostart;
    private Shortcut? _shortcut;

    internal SettingsWindow(SettingsStore settings, GlobalHotkey hotkey, Autostart autostart)
    {
        _settings = settings;
        _hotkey = hotkey;
        _autostart = autostart;
        InitializeComponent();

        var current = settings.Current;
        SetShortcut(current.Shortcut);
        if (current.Shortcut is not null && !hotkey.IsActive)
        {
            ShortcutNote.Text = "Teine rakendus kasutab seda kiirklahvi. Vali muu.";
        }

        AutostartToggle.IsChecked = autostart.IsEnabled;
        CorrectionsToggle.IsChecked = current.AllowCorrections;
        GoogleDocsToggle.IsChecked = current.CopyFromGoogleDocs;
        _loadedWords = _words = current.Dictionary;
        RefreshWords();
    }

    private PersonalDictionary _words = PersonalDictionary.Empty;

    /// <summary>The dictionary when the window opened; words may be added elsewhere meanwhile.</summary>
    private PersonalDictionary _loadedWords = PersonalDictionary.Empty;

    private void RefreshWords()
    {
        WordList.ItemsSource = _words.Words.ToList();
        EmptyDictionary.Visibility = _words.Words.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAddWord(object sender, RoutedEventArgs e)
    {
        var word = WordBox.Text.Trim();
        if (!PersonalDictionary.IsValid(word))
        {
            SaveError.Text = "Sõnas peab olema täht ja selles ei tohi olla tühikut.";
            return;
        }

        if (_words.Words.Count >= PersonalDictionary.MaximumWords)
        {
            SaveError.Text = "Sõnastik on täis.";
            return;
        }

        SaveError.Text = string.Empty;
        _words = _words.With(word);
        WordBox.Clear();
        RefreshWords();
    }

    private void OnWordKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OnAddWord(sender, e);
        }
    }

    private void OnRemoveWord(object sender, RoutedEventArgs e)
    {
        _words = _words.Without((string)((FrameworkElement)sender).Tag);
        RefreshWords();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var enabled = 1;
        _ = NativeMethods.DwmSetWindowAttribute(
            new WindowInteropHelper(this).Handle,
            NativeMethods.DwmUseImmersiveDarkMode,
            ref enabled,
            sizeof(int)
        );
    }

    protected override void OnClosed(EventArgs e)
    {
        _hotkey.Resume();
        base.OnClosed(e);
    }

    private void SetShortcut(Shortcut? shortcut)
    {
        _shortcut = shortcut;
        ShortcutBox.Text = shortcut?.Display ?? "Määramata";
        ShortcutNote.Text = "Muutmiseks klõpsa väljal ja vajuta uut klahvikombinatsiooni.";
    }

    private void OnShortcutKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (key is Key.Tab or Key.Escape or Key.Enter)
        {
            return; // Keep ordinary keyboard navigation working.
        }

        e.Handled = true;
        if (
            key
            is Key.LeftCtrl
                or Key.RightCtrl
                or Key.LeftAlt
                or Key.RightAlt
                or Key.LeftShift
                or Key.RightShift
                or Key.LWin
                or Key.RWin
        )
        {
            return;
        }

        // ModifierKeys and ShortcutModifiers share the Win32 bit values.
        if (
            !modifiers.HasFlag(ModifierKeys.Windows)
            && Shortcut.TryCreate((ShortcutModifiers)modifiers, KeyInterop.VirtualKeyFromKey(key), out var shortcut)
        )
        {
            SetShortcut(shortcut);
        }
        else
        {
            ShortcutNote.Text = "See ei sobi. Kasuta nt Ctrl + Shift + täht või Ctrl + F9.";
        }
    }

    // While recording, the current shortcut must reach this window instead of starting a check.
    private void OnShortcutFocused(object sender, KeyboardFocusChangedEventArgs e) => _hotkey.Suspend();

    private void OnShortcutBlurred(object sender, KeyboardFocusChangedEventArgs e) => _hotkey.Resume();

    private void OnDefaultShortcut(object sender, RoutedEventArgs e) => SetShortcut(Shortcut.Default);

    private void OnClearShortcut(object sender, RoutedEventArgs e) => SetShortcut(null);

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var previous = _hotkey.Shortcut;
        if (!_hotkey.TrySet(_shortcut) && _shortcut != _settings.Current.Shortcut)
        {
            SaveError.Text = "Kiirklahv on juba kasutusel. Vali muu.";
            return;
        }

        var updated = _settings.Current with
        {
            Shortcut = _shortcut,
            CopyFromGoogleDocs = GoogleDocsToggle.IsChecked == true,
            AllowCorrections = CorrectionsToggle.IsChecked == true,

            // Turning it on here accepts the description next to it. An earlier consent stays as it was.
            AllowWholeField =
                CorrectionsToggle.IsChecked == true
                && (_settings.Current.AllowWholeField || !_settings.Current.AllowCorrections),
            PersonalWords = _settings.Current.Dictionary.WithChanges(_loadedWords, _words),
        };
        if (!TrySave(updated))
        {
            _hotkey.TrySet(previous);
        }
        else if (TrySaveAutostart())
        {
            Close();
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private bool TrySaveAutostart()
    {
        try
        {
            var isWanted = AutostartToggle.IsChecked == true;
            if (isWanted != _autostart.IsEnabled)
            {
                _autostart.Set(isWanted);
            }

            return true;
        }
        catch (Exception error)
            when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            SaveError.Text = "Koos Windowsiga käivitamist ei saanud muuta.";
            return false;
        }
    }

    private bool TrySave(AppSettings settings)
    {
        try
        {
            _settings.Save(settings);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SaveError.Text = "Seadeid ei saanud salvestada.";
            return false;
        }
    }
}
