using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Karu.App.Services;
using Karu.Core;

namespace Karu.App;

public partial class MainWindow
{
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

    private ClipFilter SelectedFilter() => FilterBox.SelectedIndex switch
    {
        1 => ClipFilter.Favorites,
        2 => ClipFilter.Ace,
        3 => ClipFilter.Quad,
        4 => ClipFilter.Triple,
        5 => ClipFilter.Manual,
        _ => ClipFilter.All
    };
}
