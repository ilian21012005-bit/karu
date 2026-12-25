using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Karu.App.Services;
using Karu.Core;

namespace Karu.App;

public sealed class ClipListItem : INotifyPropertyChanged
{
    private BitmapImage? _thumbnailImage;

    public required ClipMetadata Metadata { get; init; }
    public string DisplayName => $"{Metadata.Tag switch
    {
        ClipTag.Triple => "Triplé",
        ClipTag.Quad => "Quadruplé",
        ClipTag.Ace => "Ace",
        _ => "Clip manuel"
    }} · {Metadata.CreatedAt:HH:mm:ss}";
    public string TagBadge => TagToLabel(Metadata.Tag);
    public string Subtitle => Metadata.CreatedAt.ToString("dd MMM · HH:mm");
    public string AgeLabel => FormatAge(Metadata.CreatedAt);
    public string SizeLabel => FormatSize(Metadata.VideoPath);
    public string CardMeta => $"{SizeLabel} · {Subtitle}";
    public string FavoriteGlyph => Metadata.Favorite ? "\u2605" : "\u2606";
    public string FavoriteToolTip => Metadata.Favorite ? "Retirer des favoris" : "Ajouter aux favoris";

    public Brush FavoriteForeground => Metadata.Favorite
        ? (Brush)Application.Current.Resources["StarBrush"]
        : (Brush)Application.Current.Resources["MutedBrush"];

    public Brush TagBadgeForeground => Metadata.Tag switch
    {
        ClipTag.Ace => (Brush)Application.Current.Resources["AccentBrush"],
        _ => (Brush)Application.Current.Resources["MutedBrush"]
    };

    public Brush TagBadgeBackground => Metadata.Tag switch
    {
        _ => Brushes.Transparent
    };

    public bool HasThumbnail => _thumbnailImage is not null;

    public BitmapImage? ThumbnailImage
    {
        get => _thumbnailImage;
        set
        {
            _thumbnailImage = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThumbnailImage)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasThumbnail)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static string TagToLabel(ClipTag tag) => tag switch
    {
        ClipTag.Triple => "3K",
        ClipTag.Quad => "4K",
        ClipTag.Ace => "ACE",
        _ => "MANUEL"
    };

    private static string FormatAge(DateTime when)
    {
        var span = DateTime.Now - when;
        if (span.TotalMinutes < 1) return "à l'instant";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} h";
        if (span.TotalDays < 7) return $"{(int)span.TotalDays} j";
        return when.ToString("dd MMM");
    }

    private static string FormatSize(string path)
    {
        try
        {
            if (!File.Exists(path)) return "—";
            var bytes = new FileInfo(path).Length;
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0} Ko";
            return $"{bytes / (1024.0 * 1024.0):0.#} Mo";
        }
        catch
        {
            return "—";
        }
    }
}

public sealed class FolderListItem
{
    public required ClipFolder Folder { get; init; }
    public string Name => Folder.Name;
    public FontWeight NameWeight => Folder.IsRoot ? FontWeights.SemiBold : FontWeights.Normal;
}

public partial class MainWindow : Window
{
    private readonly ClipLibrary _library = new();
    private readonly ObservableCollection<ClipListItem> _items = new();
    private readonly ObservableCollection<FolderListItem> _folders = new();
    private readonly DispatcherTimer _playTimer;
    private readonly DispatcherTimer _detailIdleTimer;
    private readonly ClipPlaybackController _clipPlayer = new();
    private bool _allowClose;
    private bool _suppressEvents;
    private bool _isDraggingClip;
    private bool _dragOccurred;
    private bool _isSeeking;
    private bool _isPlaying;
    private ClipListItem? _pressClip;
    private FolderListItem? _dropHighlight;
    private long _lastDragOverTicks;
    private const int MaxThumbCacheEntries = 64;
    private static readonly Dictionary<string, BitmapImage> ThumbCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> ThumbCacheOrder = new();
    private bool _resumeAfterSeek;
    private double _userVolume = 0.8;
    private string _directory = AppConfig.DefaultSaveDirectory();
    private string _currentFolderPath = AppConfig.DefaultSaveDirectory();
    private FileSystemWatcher? _clipWatcher;
    private DispatcherTimer? _clipWatchDebounce;
    private Point _dragStart;
    private double _killX = 0.72;
    private double _killY = 0.02;
    private double _killW = 0.27;
    private double _killH = 0.22;
    private bool _onboardingCompleted = true;
    private double _trimStartSeconds;
    private double? _trimEndSeconds;

    public MainWindow(AppConfig config)
    {
        InitializeComponent();
        AppVersionText.Text = $"Karu {UpdateChecker.CurrentVersion}";
        ClipList.ItemsSource = _items;
        FolderList.ItemsSource = _folders;
        PlayerView.MediaPlayer = _clipPlayer.MediaPlayer;
        _clipPlayer.EndReached += () => Dispatcher.BeginInvoke(OnClipPlaybackEnded);
        _clipPlayer.EncounteredError += msg => Dispatcher.BeginInvoke(() => SetStatus(msg));
        _playTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _playTimer.Tick += (_, _) => UpdatePlaybackUi();
        _detailIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _detailIdleTimer.Tick += (_, _) =>
        {
            _detailIdleTimer.Stop();
            DetailControls.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0.12, TimeSpan.FromMilliseconds(150)));
            DetailControls.IsHitTestVisible = false;
        };
        ApplyConfig(config);
        RefreshFolders();
        RefreshClips();
        UpdatePlayPauseLabel();
        EnsureClipFolderWatcher(_directory);
    }

    public event Action<AppConfig>? SettingsChanged;
    public event Action<IReadOnlyList<string>>? MissingThumbnailsRequested;
    public event Action<string>? HeroThumbnailRequested;

    /// <summary>
    /// ListBox mange la molette même avec scroll désactivé — on la renvoie au ScrollViewer parent.
    /// </summary>
    private void ClipList_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        var scroll = LibraryScrollViewer
                     ?? FindVisualParent<ScrollViewer>(sender as DependencyObject);
        if (scroll is null)
        {
            return;
        }

        scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child is not null)
        {
            if (child is T match)
            {
                return match;
            }

            child = VisualTreeHelper.GetParent(child);
        }

        return null;
    }

    public void SetStatus(string status)
    {
        StatusText.Text = status;
        var lower = status.ToLowerInvariant();
        var isError = lower.Contains("erreur") || lower.Contains("introuvable") ||
                      lower.Contains("indisponible") || lower.Contains("échoué") ||
                      lower.Contains("interrompue");
        var isWarning = lower.Contains("pause") || lower.Contains("focus") ||
                        lower.Contains("pseudo manquant") || lower.Contains("vérification");
        OcrHealthDot.Fill = isError
            ? (Brush)Application.Current.Resources["DangerBrush"]
            : isWarning
                ? new SolidColorBrush(Color.FromRgb(0xF0, 0xA0, 0x30))
                : status.StartsWith("Buffer actif", StringComparison.OrdinalIgnoreCase)
                    ? new SolidColorBrush(Color.FromRgb(0x3D, 0xC2, 0x72))
                    : new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A));
        UpdateStatusTooltip();
    }

    private void UpdateStatusTooltip()
    {
        var status = StatusText.Text;
        var hint = status switch
        {
            CaptureStatusText.WaitingForValorant => "Démarre Valorant. Karu lancera le buffer automatiquement.",
            CaptureStatusText.BufferActive => "Le buffer tourne. Appuie sur F9 pour enregistrer les dernières minutes.",
            CaptureStatusText.BufferDetectionOn => "Le buffer tourne et les clips automatiques sont prêts. F9 fonctionne aussi à tout moment.",
            CaptureStatusText.BufferNeedFocus => "Le buffer continue. Passe Valorant au premier plan pour activer la détection automatique.",
            CaptureStatusText.BufferMissingPlayer => "F9 reste disponible. Pour les clips automatiques, ajoute ton pseudo exact dans Réglages → Highlights.",
            CaptureStatusText.BufferPausedBattery => "Le buffer est suspendu pour économiser la batterie. Branche le PC ou désactive cette option dans Réglages → Capture.",
            "Encodeur introuvable" => "Karu ne trouve pas FFmpeg. Réinstalle Karu depuis la dernière version publiée, puis relance l’application.",
            "Encodeur indisponible" => "Vérifie que ton PC possède une carte NVIDIA compatible NVENC et que son pilote est à jour.",
            "Vérification du PC…" => "Karu vérifie que l’encodeur vidéo requis est disponible. Cela ne prend que quelques secondes.",
            _ when status.StartsWith("Buffer actif", StringComparison.OrdinalIgnoreCase) => "Le buffer tourne. Appuie sur F9 pour enregistrer les dernières minutes.",
            _ => "Détail : " + status
        };
        var ocr = OcrHealthText.Text;
        StatusIndicator.ToolTip = string.IsNullOrWhiteSpace(ocr) ? hint : hint + Environment.NewLine + Environment.NewLine + ocr;
    }

    public void SetPlayerNameBanner(bool show)
    {
        PlayerNameBanner.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetOcrHealth(string line, DateTime utc)
    {
        var age = DateTime.UtcNow - utc;
        var fresh = age.TotalSeconds < 8;
        var preview = string.IsNullOrWhiteSpace(line)
            ? "(vide)"
            : line.Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (preview.Length > 48)
        {
            preview = preview[..45] + "…";
        }

        OcrHealthText.Text = fresh
            ? $"Killfeed : {preview}"
            : $"Killfeed : dernière lecture {FormatAgeShort(age)}";
        UpdateStatusTooltip();
    }

    public void RunKillfeedCalibration()
    {
        var win = new CalibrationWindow();
        win.ShowDialog();
        if (!win.Confirmed)
        {
            return;
        }

        _killX = win.NormX;
        _killY = win.NormY;
        _killW = win.NormW;
        _killH = win.NormH;
        CalibrationInfo.Text =
            $"Zone killfeed : {_killX:0%} , {_killY:0%} · {_killW:0%} × {_killH:0%}";
        RaiseSettingsChanged();
    }

    public void AllowClose() => _allowClose = true;

    private static string FormatAgeShort(TimeSpan age)
    {
        if (age.TotalSeconds < 60) return $"il y a {(int)age.TotalSeconds}s";
        if (age.TotalMinutes < 60) return $"il y a {(int)age.TotalMinutes} min";
        return "il y a un moment";
    }

    public void RefreshFolders()
    {
        var selected = (FolderList.SelectedItem as FolderListItem)?.Folder.FullPath;
        _folders.Clear();
        foreach (var folder in _library.ListFolders(_directory))
        {
            _folders.Add(new FolderListItem { Folder = folder });
        }

        var match = _folders.FirstOrDefault(f =>
            string.Equals(f.Folder.FullPath, selected, StringComparison.OrdinalIgnoreCase));
        FolderList.SelectedItem = match ?? _folders.FirstOrDefault();
        _currentFolderPath = (FolderList.SelectedItem as FolderListItem)?.Folder.FullPath ?? _directory;
    }

    public void RefreshClips()
    {
        var filter = SelectedFilter();
        var selectedPath = (ClipList.SelectedItem as ClipListItem)?.Metadata.VideoPath;
        var folder = (FolderList.SelectedItem as FolderListItem)?.Folder;
        var listPath = folder?.FullPath ?? _directory;
        var recursive = folder?.IsRoot == true;
        _currentFolderPath = listPath;

        _items.Clear();
        var missingThumbs = new List<string>();
        foreach (var meta in _library.List(listPath, filter, recursive))
        {
            var item = new ClipListItem { Metadata = meta };
            var thumbPath = ClipArtifactPaths.ResolveExistingThumbnail(meta.VideoPath)
                            ?? meta.ThumbnailPath;

            if (!string.IsNullOrWhiteSpace(thumbPath) && File.Exists(thumbPath))
            {
                item.ThumbnailImage = GetCachedThumb(thumbPath, 360);
            }
            else
            {
                missingThumbs.Add(meta.VideoPath);
            }

            _items.Add(item);
        }

        if (selectedPath is not null)
        {
            ClipList.SelectedItem = _items.FirstOrDefault(i => i.Metadata.VideoPath == selectedPath);
        }

        FolderHintText.Text = recursive
            ? "Tous les clips · glisse vers un dossier"
            : $"« {folder?.Name} » · glisse pour déplacer";

        if (missingThumbs.Count > 0)
        {
            MissingThumbnailsRequested?.Invoke(missingThumbs);
        }

        EmptyLibraryPanel.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LibraryHero.Visibility = _items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var hero = _items.FirstOrDefault();
        HeroTitle.Text = hero?.DisplayName ?? "Tes clips apparaîtront ici";
        HeroMeta.Text = hero?.CardMeta ?? "Les clips Valorant seront affichés ici";
        HeroThumbnail.Source = hero?.ThumbnailImage;
        if (hero is not null)
        {
            HeroThumbnailRequested?.Invoke(hero.Metadata.VideoPath);
        }
    }

    public void SetHeroThumbnail(string videoPath, string? thumbnailPath)
    {
        var hero = _items.FirstOrDefault();
        if (hero is null || !string.Equals(hero.Metadata.VideoPath, videoPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(thumbnailPath) && File.Exists(thumbnailPath))
        {
            HeroThumbnail.Source = GetCachedThumb(thumbnailPath, 960);
        }
    }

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

    private void EnsureClipFolderWatcher(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (_clipWatcher is not null
                && string.Equals(_clipWatcher.Path, directory, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _clipWatcher?.Dispose();
            _clipWatcher = new FileSystemWatcher(directory)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName
                               | NotifyFilters.DirectoryName
                               | NotifyFilters.LastWrite
                               | NotifyFilters.CreationTime,
                Filter = "*.*"
            };
            _clipWatcher.Created += OnClipFolderChanged;
            _clipWatcher.Deleted += OnClipFolderChanged;
            _clipWatcher.Renamed += OnClipFolderRenamed;
            _clipWatcher.Changed += OnClipFolderChanged;
            _clipWatcher.EnableRaisingEvents = true;

            _clipWatchDebounce ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _clipWatchDebounce.Tick -= ClipWatchDebounce_OnTick;
            _clipWatchDebounce.Tick += ClipWatchDebounce_OnTick;
        }
        catch (Exception ex)
        {
            AppLog.Write("clip watcher: " + ex.Message);
        }
    }

    private void OnClipFolderRenamed(object sender, RenamedEventArgs e) => ScheduleClipLibraryRefresh();

    private void OnClipFolderChanged(object sender, FileSystemEventArgs e)
    {
        // Ignorer thumbs / métadonnées bruitées
        var name = Path.GetFileName(e.FullPath);
        if (name.StartsWith('.')
            || name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ScheduleClipLibraryRefresh();
    }

    private void ScheduleClipLibraryRefresh()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_clipWatchDebounce is null)
            {
                return;
            }

            _clipWatchDebounce.Stop();
            _clipWatchDebounce.Start();
        });
    }

    private void ClipWatchDebounce_OnTick(object? sender, EventArgs e)
    {
        _clipWatchDebounce?.Stop();
        RefreshFolders();
        RefreshClips();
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

    private void Calibrate_OnClick(object sender, RoutedEventArgs e) => RunKillfeedCalibration();

    private void FilterBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        RefreshClips();
    }

    private void FolderList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Pendant un drag, ne pas recharger toute la liste (cause du freeze).
        if (!IsLoaded || _suppressEvents || _isDraggingClip) return;
        RefreshClips();
    }

    private void NavClips_OnClick(object sender, RoutedEventArgs e) => ShowClipsView();

    private void HeroPlay_OnClick(object sender, RoutedEventArgs e)
    {
        if (_items.FirstOrDefault() is not { } item) return;
        ClipList.SelectedItem = item;
        OpenClipDetail(item);
    }

    private void NavSettings_OnClick(object sender, RoutedEventArgs e) => ShowSettingsView();

    private void BackToLibrary_OnClick(object sender, RoutedEventArgs e) => ShowClipsView();

    private void DetailView_OnMouseMove(object sender, MouseEventArgs e)
    {
        DetailControls.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(150)));
        DetailControls.IsHitTestVisible = true;
        _detailIdleTimer.Stop();
        _detailIdleTimer.Start();
    }

    private void ShowClipsView()
    {
        _detailIdleTimer.Stop();
        StopPlaybackHard();
        _clipPlayer.Clear();
        DetailView.Visibility = Visibility.Collapsed;
        ClipsView.Visibility = Visibility.Visible;
        SettingsView.Visibility = Visibility.Collapsed;
        NavClipsButton.Style = (Style)FindResource("NavButtonActive");
        NavSettingsButton.Style = (Style)FindResource("NavButton");
        _suppressEvents = true;
        ClipList.SelectedItem = null;
        _suppressEvents = false;
    }

    private void ShowSettingsView()
    {
        _detailIdleTimer.Stop();
        StopPlaybackHard();
        _clipPlayer.Clear();
        DetailView.Visibility = Visibility.Collapsed;
        ClipsView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Visible;
        NavClipsButton.Style = (Style)FindResource("NavButton");
        NavSettingsButton.Style = (Style)FindResource("NavButtonActive");
    }

    private void ShowDetailView(ClipListItem item)
    {
        DetailControls.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(150)));
        DetailControls.IsHitTestVisible = true;
        _detailIdleTimer.Stop();
        _detailIdleTimer.Start();
        DetailTitle.Text = item.DisplayName;
        ClipsView.Visibility = Visibility.Collapsed;
        SettingsView.Visibility = Visibility.Collapsed;
        DetailView.Visibility = Visibility.Visible;
        NavClipsButton.Style = (Style)FindResource("NavButtonActive");
        NavSettingsButton.Style = (Style)FindResource("NavButton");
        UpdateDetailNavUi();
    }

    private void PrevClip_OnClick(object sender, RoutedEventArgs e) => NavigateDetail(-1);

    private void NextClip_OnClick(object sender, RoutedEventArgs e) => NavigateDetail(1);

    private void Window_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DetailView.Visibility != Visibility.Visible)
        {
            return;
        }

        // Ne pas voler les touches dans un champ texte (réglages / etc.).
        if (Keyboard.FocusedElement is TextBox or PasswordBox or ComboBox)
        {
            return;
        }

        if (e.Key is Key.Left or Key.OemComma)
        {
            NavigateDetail(-1);
            e.Handled = true;
        }
        else if (e.Key is Key.Right or Key.OemPeriod)
        {
            NavigateDetail(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ShowClipsView();
            e.Handled = true;
        }
    }

    private void NavigateDetail(int delta)
    {
        if (DetailView.Visibility != Visibility.Visible || _items.Count == 0)
        {
            return;
        }

        var current = ClipList.SelectedItem as ClipListItem
                      ?? _items.FirstOrDefault(i =>
                          string.Equals(i.DisplayName, DetailTitle.Text, StringComparison.Ordinal));
        var index = current is null ? -1 : _items.IndexOf(current);
        if (index < 0)
        {
            // Retombe sur le chemin du player si possible.
            var src = _clipPlayer.Path;
            if (!string.IsNullOrWhiteSpace(src))
            {
                index = _items.ToList().FindIndex(i =>
                    string.Equals(i.Metadata.VideoPath, src, StringComparison.OrdinalIgnoreCase));
            }
        }

        if (index < 0)
        {
            return;
        }

        var next = index + delta;
        if (next < 0 || next >= _items.Count)
        {
            return;
        }

        OpenClipDetail(_items[next]);
    }

    private void UpdateDetailNavUi()
    {
        if (DetailView.Visibility != Visibility.Visible || _items.Count == 0)
        {
            DetailIndexText.Text = "";
            PrevClipButton.IsEnabled = false;
            NextClipButton.IsEnabled = false;
            return;
        }

        var index = -1;
        if (ClipList.SelectedItem is ClipListItem selected)
        {
            index = _items.IndexOf(selected);
        }

        if (index < 0)
        {
            index = 0;
        }

        DetailIndexText.Text = $"{index + 1} / {_items.Count}";
        PrevClipButton.IsEnabled = index > 0;
        NextClipButton.IsEnabled = index < _items.Count - 1;
    }

    private void NewFolder_OnClick(object sender, RoutedEventArgs e)
    {
        var name = PromptText("Nouveau dossier", "Nom du dossier :", "Aces");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            _library.CreateFolder(_directory, name);
            RefreshFolders();
            SetStatus($"Dossier « {ClipLibrary.SanitizeFolderName(name)} » créé.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Karu", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DeleteFolder_OnClick(object sender, RoutedEventArgs e)
    {
        if (FolderList.SelectedItem is not FolderListItem item || item.Folder.IsRoot)
        {
            MessageBox.Show("Choisis un dossier (pas « Tous les clips »).", "Karu", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var ask = MessageBox.Show(
            $"Supprimer le dossier « {item.Folder.Name} » ?\nLes clips seront remis à la racine.",
            "Karu",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (ask != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            _library.DeleteFolder(_directory, item.Folder.FullPath, deleteClips: false);
            RefreshFolders();
            RefreshClips();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Karu", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void FavoriteStar_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private void FavoriteStar_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ClipListItem item })
        {
            return;
        }

        _library.SetFavorite(item.Metadata.VideoPath, !item.Metadata.Favorite);
        RefreshClips();
    }

    private void ClipList_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _dragOccurred = false;
        _pressClip = null;

        // Ne pas démarrer un drag depuis le bouton favori.
        if (e.OriginalSource is DependencyObject src && FindAncestor<Button>(src) is not null)
        {
            return;
        }

        _pressClip = FindClipItemFromSource(e.OriginalSource);
        if (_pressClip is not null)
        {
            // Sélection sans ouvrir le détail (laisse le drag fonctionner).
            _suppressEvents = true;
            ClipList.SelectedItem = _pressClip;
            _suppressEvents = false;
        }
    }

    private void ClipList_OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragOccurred || _pressClip is null || _isDraggingClip)
        {
            _pressClip = null;
            return;
        }

        if (e.OriginalSource is DependencyObject src && FindAncestor<Button>(src) is not null)
        {
            _pressClip = null;
            return;
        }

        var item = _pressClip;
        _pressClip = null;
        OpenClipDetail(item);
    }

    private void ClipList_OnPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = FindClipItemFromSource(e.OriginalSource);
        if (item is null)
        {
            return;
        }

        _suppressEvents = true;
        ClipList.SelectedItem = item;
        _suppressEvents = false;
    }

    private void ClipList_OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressClip is null || _isDraggingClip)
        {
            return;
        }

        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject src && FindAncestor<Button>(src) is not null)
        {
            return;
        }

        var path = _pressClip.Metadata.VideoPath;
        var data = new DataObject(DataFormats.FileDrop, new[] { path });
        _dragOccurred = true;
        _isDraggingClip = true;
        try
        {
            DragDrop.DoDragDrop(ClipList, data, DragDropEffects.Move);
        }
        finally
        {
            _isDraggingClip = false;
            _pressClip = null;
            ClearDropHighlight();
        }
    }

    private void ClipContextMenu_OnOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu)
        {
            return;
        }

        var moveTo = menu.Items.OfType<MenuItem>()
            .FirstOrDefault(m => string.Equals(m.Name, "MoveToMenu", StringComparison.Ordinal)
                                 || (m.Header as string) == "Déplacer vers");
        if (moveTo is null)
        {
            return;
        }

        moveTo.Items.Clear();
        var selected = ClipList.SelectedItem as ClipListItem;
        if (selected is null)
        {
            moveTo.IsEnabled = false;
            return;
        }

        moveTo.IsEnabled = true;
        var currentDir = Path.GetDirectoryName(selected.Metadata.VideoPath) ?? "";
        foreach (var folder in _folders)
        {
            var dest = folder.Folder.IsRoot ? _directory : folder.Folder.FullPath;
            var alreadyThere = false;
            try
            {
                alreadyThere = string.Equals(
                    Path.GetFullPath(currentDir).TrimEnd('\\'),
                    Path.GetFullPath(dest).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                // ignore
            }

            var mi = new MenuItem
            {
                Header = folder.Folder.IsRoot ? "Tous les clips (racine)" : folder.Name,
                Tag = folder,
                IsEnabled = !alreadyThere
            };
            mi.Click += MoveToFolderMenu_OnClick;
            moveTo.Items.Add(mi);
        }

        if (moveTo.Items.Count == 0)
        {
            moveTo.Items.Add(new MenuItem { Header = "(aucun dossier)", IsEnabled = false });
        }
    }

    private async void MoveToFolderMenu_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: FolderListItem target } ||
            ClipList.SelectedItem is not ClipListItem item)
        {
            return;
        }

        await MoveClipsAsync(new[] { item.Metadata.VideoPath }, target).ConfigureAwait(true);
    }

    private void FolderList_OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;

        var now = Environment.TickCount64;
        if (now - _lastDragOverTicks < 32)
        {
            return;
        }

        _lastDragOverTicks = now;

        var item = GetFolderItemAt(e.GetPosition(FolderList));
        if (item is null || ReferenceEquals(item, _dropHighlight))
        {
            return;
        }

        ClearDropHighlight();
        _dropHighlight = item;
        if (FolderList.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem container &&
            FindDescendant<Border>(container) is { } chip)
        {
            chip.BorderBrush = (Brush)FindResource("AccentBrush");
            chip.Background = (Brush)FindResource("AccentDimBrush");
        }
    }

    private void FolderList_OnDragLeave(object sender, DragEventArgs e)
    {
        // Ne clear que si on quitte vraiment la liste (pas un enfant).
        var pos = e.GetPosition(FolderList);
        if (pos.X < 0 || pos.Y < 0 || pos.X > FolderList.ActualWidth || pos.Y > FolderList.ActualHeight)
        {
            ClearDropHighlight();
        }
    }

    private async void FolderList_OnDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        var target = GetFolderItemAt(e.GetPosition(FolderList))
                     ?? _dropHighlight
                     ?? FolderList.SelectedItem as FolderListItem;
        ClearDropHighlight();
        if (target is null)
        {
            return;
        }

        var files = ((string[])e.Data.GetData(DataFormats.FileDrop)!)
            .Where(f =>
                f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) &&
                PathSafety.IsUnderRoot(_directory, f))
            .ToArray();
        if (files.Length == 0)
        {
            return;
        }

        await MoveClipsAsync(files, target).ConfigureAwait(true);
    }

    private async Task MoveClipsAsync(IReadOnlyList<string> files, FolderListItem target)
    {
        var dest = target.Folder.IsRoot ? _directory : target.Folder.FullPath;
        if (!PathSafety.IsUnderRoot(_directory, dest) || files.Count == 0)
        {
            return;
        }

        var root = _directory;
        var folderName = target.Folder.IsRoot ? "Tous les clips" : target.Folder.Name;
        SetStatus("Déplacement…");

        var wasDetail = DetailView.Visibility == Visibility.Visible;
        StopPlaybackHard();
        _clipPlayer.Clear();
        if (wasDetail)
        {
            ShowClipsView();
        }

        try
        {
            var moved = await Task.Run(() =>
            {
                var results = new List<string>(files.Count);
                foreach (var file in files)
                {
                    results.Add(_library.MoveClip(root, file, dest));
                }

                return results;
            }).ConfigureAwait(true);

            ApplyMoveToList(files, moved, target);
            SetStatus($"Clip déplacé vers « {folderName} ».");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Karu", MessageBoxButton.OK, MessageBoxImage.Warning);
            SetStatus("Déplacement échoué.");
            RefreshClips();
        }
    }

    private void ApplyMoveToList(IReadOnlyList<string> sources, IReadOnlyList<string> destinations, FolderListItem target)
    {
        var folder = (FolderList.SelectedItem as FolderListItem)?.Folder;
        var viewingRoot = folder?.IsRoot == true;
        var viewingTarget = folder is not null &&
            string.Equals(folder.FullPath, target.Folder.FullPath, StringComparison.OrdinalIgnoreCase);

        for (var i = 0; i < sources.Count; i++)
        {
            var src = sources[i];
            var item = _items.FirstOrDefault(x =>
                string.Equals(x.Metadata.VideoPath, src, StringComparison.OrdinalIgnoreCase));
            if (item is null)
            {
                continue;
            }

            // Vue dossier source : le clip part → on l'enleve.
            // Vue racine : il reste visible.
            // Vue dossier cible : rien a enlever (il n'y etait pas).
            if (!viewingRoot)
            {
                _items.Remove(item);
            }
            else
            {
                // Met a jour le chemin en place (meme objet UI / meme miniature).
                item.Metadata.VideoPath = destinations[i];
                item.Metadata.ThumbnailPath = ClipArtifactPaths.ResolveExistingThumbnail(destinations[i]);
            }
        }

        if (viewingTarget && !viewingRoot)
        {
            // Optionnel : pas de reload lourd ; l'utilisateur verra le clip en ouvrant le dossier.
        }

        _suppressEvents = true;
        FolderList.SelectedItem = target;
        _suppressEvents = false;
    }

    private static BitmapImage? GetCachedThumb(string thumbPath, int decodeWidth = 360)
    {
        lock (ThumbCache)
        {
            if (ThumbCache.TryGetValue(thumbPath, out var cached))
            {
                ThumbCacheOrder.Remove(thumbPath);
                ThumbCacheOrder.AddLast(thumbPath);
                return cached;
            }
        }

        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(thumbPath);
            img.DecodePixelWidth = decodeWidth;
            img.EndInit();
            img.Freeze();
            lock (ThumbCache)
            {
                ThumbCache[thumbPath] = img;
                ThumbCacheOrder.Remove(thumbPath);
                ThumbCacheOrder.AddLast(thumbPath);
                while (ThumbCacheOrder.Count > MaxThumbCacheEntries)
                {
                    var oldest = ThumbCacheOrder.First!.Value;
                    ThumbCacheOrder.RemoveFirst();
                    ThumbCache.Remove(oldest);
                }
            }

            return img;
        }
        catch
        {
            return null;
        }
    }

    private void ClearDropHighlight()
    {
        if (_dropHighlight is null)
        {
            return;
        }

        if (FolderList.ItemContainerGenerator.ContainerFromItem(_dropHighlight) is ListBoxItem container &&
            FindDescendant<Border>(container) is { } chip)
        {
            chip.ClearValue(Border.BorderBrushProperty);
            chip.ClearValue(Border.BackgroundProperty);
            chip.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            chip.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        }

        _dropHighlight = null;
    }

    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            var nested = FindDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static ClipListItem? FindClipItemFromSource(object? source)
    {
        if (source is not DependencyObject current)
        {
            return null;
        }

        while (current is not null)
        {
            if (current is FrameworkElement { DataContext: ClipListItem item })
            {
                return item;
            }

            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private FolderListItem? GetFolderItemAt(Point position)
    {
        var element = FolderList.InputHitTest(position) as DependencyObject;
        while (element is not null)
        {
            if (element is ListBoxItem listItem)
            {
                return listItem.DataContext as FolderListItem;
            }

            element = System.Windows.Media.VisualTreeHelper.GetParent(element);
        }

        return null;
    }

    private static string? PromptText(string title, string message, string defaultValue)
    {
        // Couleurs en dur : le style TextBox themé cassait le contraste (texte illisible).
        var bg = new SolidColorBrush(Color.FromRgb(0x08, 0x08, 0x0A));
        var fieldBg = new SolidColorBrush(Color.FromRgb(0x2C, 0x2C, 0x32));
        var border = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x60));
        var white = Brushes.White;
        var select = new SolidColorBrush(Color.FromRgb(0x9E, 0x1B, 0x2A));

        var win = new Window
        {
            Title = title,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            Background = bg,
            Foreground = white,
            Owner = Application.Current.MainWindow,
            ShowInTaskbar = false
        };

        var box = new TextBox
        {
            // Ignore le ControlTemplate app (source du texte invisible).
            Style = null,
            Text = defaultValue,
            Height = 34,
            Margin = new Thickness(0, 8, 0, 16),
            Padding = new Thickness(10, 6, 10, 6),
            VerticalContentAlignment = VerticalAlignment.Center,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = white,
            Background = fieldBg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CaretBrush = white,
            SelectionBrush = select,
            SelectionOpacity = 0.55
        };
        var ok = new Button
        {
            Content = "OK",
            Width = 88,
            Height = 32,
            Margin = new Thickness(0, 0, 8, 0),
            IsDefault = true
        };
        var cancel = new Button
        {
            Content = "Annuler",
            Width = 88,
            Height = 32,
            IsCancel = true
        };
        string? result = null;
        ok.Click += (_, _) => { result = box.Text; win.DialogResult = true; };
        cancel.Click += (_, _) => win.DialogResult = false;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock
        {
            Text = message,
            Margin = new Thickness(0, 0, 0, 4),
            Foreground = white,
            FontSize = 13
        });
        root.Children.Add(box);
        root.Children.Add(buttons);
        win.Content = root;

        win.Loaded += (_, _) =>
        {
            box.Focus();
            box.CaretIndex = box.Text?.Length ?? 0;
            // Pas de SelectAll : la selection rouge sombre rendait le texte invisible.
        };
        return win.ShowDialog() == true ? result : null;
    }

    private void ClipList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Ouverture détail gérée au MouseUp (pour ne pas casser le drag & drop).
    }

    private void OpenClipDetail(ClipListItem item)
    {
        try
        {
            _suppressEvents = true;
            ClipList.SelectedItem = item;
            StopPlaybackHard();
            ShowDetailView(item);
            _clipPlayer.Open(item.Metadata.VideoPath);
            ApplyUserVolume();
            UpdatePlayPauseLabel();
            TagBox.SelectedIndex = item.Metadata.Tag switch
            {
                ClipTag.Triple => 1,
                ClipTag.Quad => 2,
                ClipTag.Ace => 3,
                _ => 0
            };
            _trimStartSeconds = 0;
            _trimEndSeconds = null;
            UpdateTrimRangeText();
            UpdateDetailNavUi();
            _suppressEvents = false;
        }
        catch
        {
            _suppressEvents = false;
            SetStatus("Impossible de lire ce clip.");
        }
    }

    private void TrimMarkIn_OnClick(object sender, RoutedEventArgs e)
    {
        _trimStartSeconds = Math.Max(0, _clipPlayer.Position.TotalSeconds);
        if (_trimEndSeconds is { } end && end <= _trimStartSeconds)
        {
            _trimEndSeconds = null;
        }

        UpdateTrimRangeText();
    }

    private void TrimMarkOut_OnClick(object sender, RoutedEventArgs e)
    {
        var pos = Math.Max(0, _clipPlayer.Position.TotalSeconds);
        if (pos <= _trimStartSeconds)
        {
            SetStatus("La fin doit être après le début.");
            return;
        }

        _trimEndSeconds = pos;
        UpdateTrimRangeText();
    }

    private async void TrimExport_OnClick(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is not ClipListItem item || !File.Exists(item.Metadata.VideoPath))
        {
            return;
        }

        var end = _trimEndSeconds ?? _clipPlayer.Duration.TotalSeconds;
        if (end <= _trimStartSeconds + 0.2)
        {
            SetStatus("Marque début + fin (ou fin = durée totale).");
            return;
        }

        var ffmpeg = FfmpegLocator.Find();
        if (ffmpeg is null)
        {
            SetStatus("FFmpeg introuvable pour le trim.");
            return;
        }

        SetStatus("Export trim…");
        var start = _trimStartSeconds;
        var path = item.Metadata.VideoPath;
        var result = await Task.Run(() => ClipTrimService.TrimAsync(ffmpeg, path, start, end));
        if (!result.Ok)
        {
            SetStatus(result.Error ?? "Trim échoué.");
            return;
        }

        if (result.OutputPath is not null)
        {
            _library.Register(result.OutputPath, item.Metadata.Tag);
        }

        RefreshClips();
        SetStatus("Trim exporté · " + Path.GetFileName(result.OutputPath));
    }

    private void UpdateTrimRangeText()
    {
        if (_trimEndSeconds is { } end)
        {
            TrimRangeText.Text = $"{FormatClock(_trimStartSeconds)} → {FormatClock(end)}";
        }
        else if (_trimStartSeconds > 0.05)
        {
            TrimRangeText.Text = $"Début {FormatClock(_trimStartSeconds)}";
        }
        else
        {
            TrimRangeText.Text = "";
        }
    }

    private static string FormatClock(double seconds)
    {
        if (seconds < 0) seconds = 0;
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes}:{ts.Seconds:00}";
    }

    private void OpenSelectedClip_OnClick(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is ClipListItem item)
        {
            OpenClipDetail(item);
        }
    }

    private void RevealClip_OnClick(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is not ClipListItem item ||
            !PathSafety.IsUnderRoot(_directory, item.Metadata.VideoPath) ||
            !File.Exists(item.Metadata.VideoPath))
        {
            return;
        }

        var fullPath = Path.GetFullPath(item.Metadata.VideoPath);
        if (fullPath.Contains('"') || fullPath.Any(char.IsControl))
        {
            return;
        }

        // explorer.exe exige /select,"<chemin>" (ArgumentList mettrait les guillemets autour de /select, aussi et casserait les espaces).
        Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            Arguments = $"/select,\"{fullPath}\"",
            UseShellExecute = false
        });
    }

    private void CopyPath_OnClick(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is not ClipListItem item)
        {
            return;
        }

        try
        {
            Clipboard.SetText(item.Metadata.VideoPath);
            SetStatus("Chemin copié.");
        }
        catch
        {
            SetStatus("Impossible de copier le chemin.");
        }
    }

    private void PlayPause_OnClick(object sender, RoutedEventArgs e)
    {
        if (!_clipPlayer.HasMedia)
        {
            return;
        }

        if (_isPlaying)
        {
            PausePlayback();
        }
        else
        {
            StartPlayback();
        }
    }

    private void SeekBack_OnClick(object sender, RoutedEventArgs e) => SeekBy(TimeSpan.FromSeconds(-5));

    private void SeekForward_OnClick(object sender, RoutedEventArgs e) => SeekBy(TimeSpan.FromSeconds(5));

    private void SeekBy(TimeSpan delta)
    {
        if (!_clipPlayer.HasDuration)
        {
            return;
        }

        var next = _clipPlayer.Position + delta;
        if (next < TimeSpan.Zero) next = TimeSpan.Zero;
        if (next > _clipPlayer.Duration) next = _clipPlayer.Duration;
        SeekTo(next, resumeIfWasPlaying: true);
    }

    private void SeekTo(TimeSpan position, bool resumeIfWasPlaying)
    {
        if (!_clipPlayer.HasDuration || !_clipPlayer.HasMedia)
        {
            return;
        }

        var wasPlaying = _isPlaying;
        PausePlayback();
        _clipPlayer.Position = position;
        UpdatePlaybackUi();

        if (resumeIfWasPlaying && wasPlaying)
        {
            StartPlayback();
        }
    }

    private void StartPlayback()
    {
        if (!_clipPlayer.HasMedia)
        {
            return;
        }

        ApplyUserVolume();
        _clipPlayer.Play();
        _isPlaying = true;
        _playTimer.Start();
        UpdatePlayPauseLabel();
    }

    private void PausePlayback()
    {
        try
        {
            _clipPlayer.Pause();
        }
        catch
        {
            // ignore
        }

        _isPlaying = false;
        _playTimer.Stop();
        UpdatePlayPauseLabel();
        UpdatePlaybackUi();
    }

    private void StopPlaybackHard()
    {
        _playTimer.Stop();
        _isPlaying = false;
        _isSeeking = false;
        try
        {
            _clipPlayer.Stop();
        }
        catch
        {
            // ignore
        }

        SeekSlider.Value = 0;
        TimeText.Text = "0:00 / 0:00";
        UpdatePlayPauseLabel();
    }

    private void ApplyUserVolume()
    {
        _userVolume = Math.Clamp(VolumeSlider.Value, 0, 1);
        _clipPlayer.Volume = _userVolume;
        VolumeText.Text = $"{(int)Math.Round(_userVolume * 100)}%";
    }

    private void VolumeSlider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        ApplyUserVolume();
    }

    private void SeekSlider_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isSeeking = true;
        _resumeAfterSeek = _isPlaying;
        PausePlayback();
    }

    private void SeekSlider_OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_clipPlayer.HasDuration)
        {
            _clipPlayer.Position = TimeSpan.FromSeconds(SeekSlider.Value);
        }

        _isSeeking = false;
        UpdatePlaybackUi();

        if (_resumeAfterSeek)
        {
            StartPlayback();
        }

        _resumeAfterSeek = false;
    }

    private void SeekSlider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || !_isSeeking || !_clipPlayer.HasDuration)
        {
            return;
        }

        var preview = TimeSpan.FromSeconds(SeekSlider.Value);
        TimeText.Text = $"{FormatTime(preview)} / {FormatTime(_clipPlayer.Duration)}";
    }

    private void OnClipPlaybackEnded()
    {
        PausePlayback();
        if (_clipPlayer.HasDuration)
        {
            _clipPlayer.Position = _clipPlayer.Duration;
            UpdatePlaybackUi();
        }
    }

    private void UpdatePlaybackUi()
    {
        if (!_clipPlayer.HasDuration)
        {
            TimeText.Text = "0:00 / 0:00";
            return;
        }

        var total = _clipPlayer.Duration;
        var pos = _clipPlayer.Position;
        if (!_isSeeking)
        {
            SeekSlider.Maximum = Math.Max(0.1, total.TotalSeconds);
            SeekSlider.Value = Math.Clamp(pos.TotalSeconds, 0, SeekSlider.Maximum);
        }

        TimeText.Text = $"{FormatTime(pos)} / {FormatTime(total)}";
    }

    private void UpdatePlayPauseLabel()
    {
        PlayPauseButton.Content = _isPlaying ? "\u23F8" : "\u25B6";
        PlayPauseButton.ToolTip = _isPlaying ? "Pause" : "Lecture";
    }

    private static string FormatTime(TimeSpan time)
    {
        if (time.TotalHours >= 1)
        {
            return time.ToString(@"h\:mm\:ss");
        }

        return time.ToString(@"m\:ss");
    }

    private void Delete_OnClick(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is not ClipListItem item) return;
        var ask = MessageBox.Show(
            $"Supprimer {item.DisplayName} ?",
            "Karu",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (ask != MessageBoxResult.Yes) return;

        StopPlaybackHard();
        _clipPlayer.Clear();
        _library.Delete(_directory, item.Metadata.VideoPath);
        ShowClipsView();
        RefreshClips();
    }

    private void TagBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _suppressEvents) return;
        if (ClipList.SelectedItem is not ClipListItem item) return;
        var tag = TagBox.SelectedIndex switch
        {
            1 => ClipTag.Triple,
            2 => ClipTag.Quad,
            3 => ClipTag.Ace,
            _ => ClipTag.Manual
        };
        if (item.Metadata.Tag == tag) return;
        var path = item.Metadata.VideoPath;
        _library.SetTag(path, tag);
        var stayInDetail = DetailView.Visibility == Visibility.Visible;
        RefreshClips();
        if (!stayInDetail)
        {
            return;
        }

        var again = _items.FirstOrDefault(i =>
            string.Equals(i.Metadata.VideoPath, path, StringComparison.OrdinalIgnoreCase));
        if (again is null)
        {
            ShowClipsView();
            return;
        }

        _suppressEvents = true;
        ClipList.SelectedItem = again;
        DetailTitle.Text = again.DisplayName;
        _suppressEvents = false;
    }

    private void OpenFolder_OnClick(object sender, RoutedEventArgs e)
    {
        var path = (FolderList.SelectedItem as FolderListItem)?.Folder.FullPath ?? _directory;
        if (!PathSafety.IsUnderRoot(_directory, path))
        {
            return;
        }

        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_allowClose)
        {
            _clipWatcher?.Dispose();
            _clipWatcher = null;
            _clipWatchDebounce?.Stop();
            StopPlaybackHard();
            _clipPlayer.Dispose();
            return;
        }

        e.Cancel = true;
        StopPlaybackHard();
        Hide();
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

    private ClipFilter SelectedFilter() => FilterBox.SelectedIndex switch
    {
        1 => ClipFilter.Favorites,
        2 => ClipFilter.Ace,
        3 => ClipFilter.Quad,
        4 => ClipFilter.Triple,
        5 => ClipFilter.Manual,
        _ => ClipFilter.All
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
