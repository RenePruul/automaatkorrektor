using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Automaatkorrektor.Core;

namespace Automaatkorrektor.App;

public partial class SettingsWindow : Window
{
    private readonly SettingsStore _settings;
    private readonly GlobalHotkey _hotkey;
    private Shortcut? _shortcut;

    internal SettingsWindow(SettingsStore settings, GlobalHotkey hotkey)
    {
        _settings = settings;
        _hotkey = hotkey;
        InitializeComponent();

        var current = settings.Current;
        SetShortcut(current.Shortcut);
        if (current.Shortcut is not null && !hotkey.IsActive)
        {
            ShortcutNote.Text = "Teine rakendus kasutab seda kiirklahvi. Vali muu.";
        }

        var isDefaultService = current.Endpoint == ServiceEndpoint.Default;
        AddressBox.Text = isDefaultService ? string.Empty : current.Endpoint.BaseUrl;
        LocalService.IsChecked = isDefaultService;
        CustomService.IsChecked = !isDefaultService;
        CorrectionsToggle.IsChecked = current.AllowCorrections;
        GoogleDocsToggle.IsChecked = current.CopyFromGoogleDocs;
        AdvancedToggle.IsChecked = current.ShowAdvanced;
        _loadedWords = _words = current.Dictionary;
        RefreshWords();
        RefreshService();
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

    private void OnServiceChanged(object sender, RoutedEventArgs e) => RefreshService();

    private ServiceEndpoint? SelectedEndpoint()
    {
        if (CustomService.IsChecked != true)
        {
            return ServiceEndpoint.Default;
        }

        return ServiceEndpoint.TryParse(AddressBox.Text.Trim(), out var endpoint) ? endpoint : null;
    }

    private void RefreshService()
    {
        if (!IsInitialized)
        {
            return;
        }

        SaveError.Text = string.Empty;
        var showAdvanced = AdvancedToggle.IsChecked == true;
        var endpoint = SelectedEndpoint();
        AdvancedPanel.Visibility = showAdvanced ? Visibility.Visible : Visibility.Collapsed;

        // Where text goes must stay visible even when advanced options are hidden.
        ServiceSummary.Visibility = showAdvanced ? Visibility.Collapsed : Visibility.Visible;
        ServiceSummary.Text = endpoint switch
        {
            null => "Keeleteenus: aadress on poolik",
            { IsLocal: true } => "Keeleteenus: see arvuti",
            _ => $"Keeleteenus: {endpoint.BaseUrl}",
        };

        AddressBox.IsEnabled = CustomService.IsChecked == true;
        AddressNote.Visibility = AddressBox.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        AddressNote.Text = endpoint switch
        {
            null => "Sisesta aadress kujul https://keel.example.ee. Ilma HTTPS-ita sobib ainult see arvuti.",
            { IsLocal: true } => "Tekst jääb sellesse arvutisse.",
            _ when _settings.Current.MaySendTo(endpoint) => "Oled lubanud sellele teenusele teksti saata.",
            _ => "Enne esimest saatmist küsitakse sinu luba.",
        };
        RevokeButton.Visibility = _settings.Current.ConsentedOrigin is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnRevokeConsent(object sender, RoutedEventArgs e)
    {
        if (TrySave(_settings.Current with { ConsentedOrigin = null }))
        {
            RefreshService();
        }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (SelectedEndpoint() is not { } endpoint)
        {
            AdvancedToggle.IsChecked = true;
            SaveError.Text = "Keeleteenuse aadress ei sobi.";
            AddressBox.Focus();
            return;
        }

        var previous = _hotkey.Shortcut;
        if (!_hotkey.TrySet(_shortcut) && _shortcut != _settings.Current.Shortcut)
        {
            SaveError.Text = "Kiirklahv on juba kasutusel. Vali muu.";
            return;
        }

        var updated = _settings.Current with
        {
            Endpoint = endpoint,
            Shortcut = _shortcut,
            ShowAdvanced = AdvancedToggle.IsChecked == true,
            CopyFromGoogleDocs = GoogleDocsToggle.IsChecked == true,
            AllowCorrections = CorrectionsToggle.IsChecked == true,
            PersonalWords = _settings.Current.Dictionary.WithChanges(_loadedWords, _words),
        };
        if (TrySave(updated))
        {
            Close();
        }
        else
        {
            _hotkey.TrySet(previous);
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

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
