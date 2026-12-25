using System.IO;
using System.Windows;
using System.Windows.Input;
using Karu.App.Services;
using Karu.Core;

namespace Karu.App;

public partial class MainWindow
{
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
}
