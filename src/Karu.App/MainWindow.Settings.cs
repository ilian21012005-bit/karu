using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Karu.App.Services;
using Karu.Core;

namespace Karu.App;

public partial class MainWindow
{
    public void ApplyConfig(AppConfig config)
    {
        _suppressEvents = true;
        _directory = config.SaveDirectory;
        _currentFolderPath = config.SaveDirectory;
        _onboardingCompleted = config.OnboardingCompleted;
        _killX = config.KillfeedX;
        _killY = config.KillfeedY;
        _killW = config.KillfeedW;
        _killH = config.KillfeedH;
        DurationSlider.Value = config.BufferSeconds;
        DurationValueText.Text = FormatDuration(config.BufferSeconds);
        HotkeyBox.Text = config.Hotkey;
        FolderBox.Text = config.SaveDirectory;
        HighlightsEnabledCheck.IsChecked = config.HighlightsEnabled;
        AutoTripleCheck.IsChecked = config.AutoTriple;
        AutoQuadCheck.IsChecked = config.AutoQuad;
        AutoAceCheck.IsChecked = config.AutoAce;
        PlayerNameBox.Text = config.PlayerName;
        SetPlayerNameBanner(config.HighlightsEnabled && string.IsNullOrWhiteSpace(config.PlayerName));
        CooldownSlider.Value = config.HighlightCooldownSeconds;
        CooldownValueText.Text = $"{config.HighlightCooldownSeconds} s";
        CalibrationInfo.Text =
            $"Zone killfeed : {_killX:0%} , {_killY:0%} · {_killW:0%} × {_killH:0%}";
        var themeIndex = ThemeService.IndexOf(config.Theme);
        ThemeBox.SelectedIndex = themeIndex >= 0 && themeIndex < ThemeBox.Items.Count
            ? themeIndex
            : 0;
        StartWithWindowsCheck.IsChecked = config.StartWithWindows;
        PauseOnBatteryCheck.IsChecked = config.PauseBufferOnBattery;
        CheckUpdatesCheck.IsChecked = config.CheckUpdatesOnStartup;
        ThemeService.Apply(config.Theme);
        Background = (Brush)Application.Current.Resources["BgBrush"];
        Foreground = (Brush)Application.Current.Resources["TextBrush"];
        EnsureClipFolderWatcher(_directory);
        _suppressEvents = false;
    }

    private void ThemeBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _suppressEvents) return;
        var theme = ThemeService.IdAt(ThemeBox.SelectedIndex);
        ThemeService.Apply(theme);
        Background = (Brush)Application.Current.Resources["BgBrush"];
        Foreground = (Brush)Application.Current.Resources["TextBrush"];
        RefreshClips();
        RaiseSettingsChanged();
    }

    private async void CheckUpdates_OnClick(object sender, RoutedEventArgs e)
    {
        UpdateInfoText.Text = "Vérification…";
        var result = await UpdateChecker.CheckLatestAsync();
        UpdateInfoText.Text = result.Message ?? "";
        if (result.UpdateAvailable &&
            PathSafety.IsTrustedGitHubReleaseUrl(result.ReleaseUrl, UpdateChecker.GitHubOwner, UpdateChecker.GitHubRepo))
        {
            var ask = MessageBox.Show(
                result.Message + "\n\nOuvrir la page de téléchargement ?",
                "Karu",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (ask == MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo(result.ReleaseUrl!) { UseShellExecute = true });
            }
        }
    }

    public void ShowUpdateNotice(string message) => UpdateInfoText.Text = message;

    private void DurationSlider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _suppressEvents) return;
        DurationValueText.Text = FormatDuration((int)DurationSlider.Value);
        RaiseSettingsChanged();
    }

    private void CooldownSlider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _suppressEvents) return;
        CooldownValueText.Text = $"{(int)CooldownSlider.Value} s";
        RaiseSettingsChanged();
    }

    private void SettingsCheck_OnChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _suppressEvents) return;
        RaiseSettingsChanged();
    }

    private void PlayerNameBox_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || _suppressEvents) return;
        RaiseSettingsChanged();
    }

    private void HotkeyBox_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.Escape)
        {
            return;
        }

        var keyName = NormalizeWpfKey(key);
        if (keyName is null)
        {
            return;
        }

        var chord = new HotkeyChord(
            (Keyboard.Modifiers & ModifierKeys.Control) != 0,
            (Keyboard.Modifiers & ModifierKeys.Alt) != 0,
            (Keyboard.Modifiers & ModifierKeys.Shift) != 0,
            keyName);

        if (!HotkeyParser.IsSupportedByRegisterHotKey(chord))
        {
            return;
        }

        HotkeyBox.Text = HotkeyParser.ToDisplay(chord);
        RaiseSettingsChanged();
    }

    private void BrowseButton_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Dossier des clips",
            InitialDirectory = Directory.Exists(FolderBox.Text)
                ? FolderBox.Text
                : AppConfig.DefaultSaveDirectory()
        };

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        if (!PathSafety.TryEnsureWritableDirectory(dialog.FolderName, out var full, out var error))
        {
            MessageBox.Show(error ?? "Dossier inaccessible.", "Karu", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        FolderBox.Text = full;
        _directory = full;
        RaiseSettingsChanged();
        RefreshFolders();
        RefreshClips();
    }

    private void RaiseSettingsChanged()
    {
        var config = BuildConfigFromUi();
        config.Clamp();
        var rootChanged = !string.Equals(_directory, config.SaveDirectory, StringComparison.OrdinalIgnoreCase);
        _directory = config.SaveDirectory;
        SettingsChanged?.Invoke(config);
        if (rootChanged)
        {
            EnsureClipFolderWatcher(_directory);
            RefreshFolders();
            RefreshClips();
        }
    }

    private AppConfig BuildConfigFromUi() => new()
    {
        BufferSeconds = (int)DurationSlider.Value,
        Hotkey = HotkeyBox.Text,
        SaveDirectory = FolderBox.Text,
        HighlightsEnabled = HighlightsEnabledCheck.IsChecked == true,
        AutoTriple = AutoTripleCheck.IsChecked == true,
        AutoQuad = AutoQuadCheck.IsChecked == true,
        AutoAce = AutoAceCheck.IsChecked == true,
        PlayerName = PlayerNameBox.Text,
        HighlightCooldownSeconds = (int)CooldownSlider.Value,
        Theme = ThemeService.IdAt(ThemeBox.SelectedIndex),
        StartWithWindows = StartWithWindowsCheck.IsChecked == true,
        PauseBufferOnBattery = PauseOnBatteryCheck.IsChecked == true,
        CheckUpdatesOnStartup = CheckUpdatesCheck.IsChecked == true,
        OnboardingCompleted = _onboardingCompleted,
        KillfeedX = _killX,
        KillfeedY = _killY,
        KillfeedW = _killW,
        KillfeedH = _killH
    };

    private static string FormatDuration(int seconds)
    {
        if (seconds < 60) return $"{seconds} s";
        var minutes = seconds / 60;
        var rest = seconds % 60;
        return rest == 0 ? $"{minutes} min" : $"{minutes} min {rest} s";
    }

    private static string? NormalizeWpfKey(Key key)
    {
        var name = key.ToString();
        if (name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1]))
        {
            return name[1].ToString();
        }

        return name;
    }
}
