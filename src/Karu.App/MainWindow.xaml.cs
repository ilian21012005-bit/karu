using System.Collections.ObjectModel;
using System.ComponentModel;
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

    public void AllowClose() => _allowClose = true;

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
}
